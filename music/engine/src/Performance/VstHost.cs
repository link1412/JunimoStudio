using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Junimo.Engine.Output;

namespace Junimo.Engine.Performance
{
    /// <summary>An instrument was loaded, or couldn't be.</summary>
    /// <param name="Name">The instrument's name, or why it couldn't be loaded.</param>
    /// <param name="Latency">How many samples late its sound comes (most instruments: 0).</param>
    /// <param name="Audible">Whether it makes a sound: without a patch it may not.</param>
    public readonly record struct LoadResult(int Unit, bool Ok, string Name, int Latency, bool Audible);

    /// <summary>
    /// junimo-vst3 (music/engine/plugin; DESIGN.md has the protocol) as a child process. A thread writes and a thread
    /// reads, so a helper that hangs or dies never blocks the caller: a render waits no longer than it's told to.
    /// The events are raised on the reading thread.
    /// </summary>
    public sealed class VstHost : IDisposable
    {
        private const uint ProtocolVersion = 1;

        /// <summary>The program's file name on this system.</summary>
        public static string FileName => OperatingSystem.IsWindows() ? "junimo-vst3.exe" : "junimo-vst3";

        /// <summary>Whether there's a junimo-vst3 for this system.</summary>
        public static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

        private readonly Process process;
        private readonly BlockingCollection<byte[]> outgoing = new();
        private readonly ManualResetEventSlim audioReady = new(false);
        private readonly Action<string> log;
        private byte[]? audio;          // the answer, until it's collected
        private byte[]? collected;      // the last one collected: its array is used again
        private long asked = -1;        // the start of the stretch asked for, until its answer is collected
        private volatile bool started;
        private volatile bool dead;

        public event Action<LoadResult>? Loaded;

        /// <summary>A loaded unit's sound comes this many samples late from now on.</summary>
        public event Action<int, int>? LatencyChanged;

        /// <summary>The instrument's window opened or closed.</summary>
        public event Action<int, bool>? Window;

        /// <summary>A preset was saved, or couldn't be.</summary>
        public event Action<int, bool, string>? Saved;

        /// <param name="errorLog">Where what the helper and its plug-ins print goes (the last run's is kept beside it, .old);
        /// null: this process's stderr.</param>
        public VstHost(string path, int rate, bool offline, double pace, Action<string> log, string? errorLog = null)
        {
            this.log = log;
            if (!File.Exists(path))
                throw new FileNotFoundException("there's no junimo-vst3", path);
            var start = new ProcessStartInfo(path)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = errorLog != null,
                StandardErrorEncoding = errorLog != null ? Encoding.UTF8 : null,    // Windows would take it for its own code page
                UseShellExecute = false,
            };
            if (OperatingSystem.IsMacOS())
            {
                chmod(path, 0x1ED);     // rwxr-xr-x: unzipping it may have lost that
                // arch starts it as what the Mac is. The game runs under Rosetta, and started from there the helper would too,
                // where an instrument has its Intel code only, and runs slower
                start.FileName = "/usr/bin/arch";
                if (AppleSilicon)
                    start.ArgumentList.Add("-arm64");
                start.ArgumentList.Add("-x86_64");
                start.ArgumentList.Add(path);
            }
            foreach (string argument in new[]
                     {
                         "--rate", rate.ToString(CultureInfo.InvariantCulture), "--offline", offline ? "1" : "0",
                         "--pace", pace.ToString(CultureInfo.InvariantCulture)
                     })
                start.ArgumentList.Add(argument);
            TextWriter? errors = errorLog == null ? null : OpenLog(errorLog);
            try
            {
                process = Process.Start(start) ?? throw new InvalidOperationException($"can't start {path}");
            }
            catch
            {
                errors?.Dispose();
                throw;
            }
            if (errors != null)
            {
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data != null)
                        errors.WriteLine(e.Data);
                    else
                        errors.Dispose();       // it has ended
                };
                process.BeginErrorReadLine();
            }
            new Thread(Write) { IsBackground = true, Name = "junimo-vst3 writer" }.Start();
            new Thread(Read) { IsBackground = true, Name = "junimo-vst3 reader" }.Start();
        }

        public bool Alive => !dead;

        /// <summary>It has said hello. A downloaded one may never get to: see <see cref="Quarantined"/>.</summary>
        public bool Started => started;

        /// <summary>Whether macOS has a file down as downloaded. It doesn't run such a program unless Apple has notarized it
        /// or the player has allowed it (System Settings > Privacy &amp; Security).</summary>
        public static bool Quarantined(string path) => OperatingSystem.IsMacOS() && getxattr(path, "com.apple.quarantine", IntPtr.Zero, 0, 0, 0) >= 0;

        public void Load(int unit, string plugin, string preset)
        {
            byte[] a = Encoding.UTF8.GetBytes(plugin), b = Encoding.UTF8.GetBytes(preset);
            var body = new byte[2 + 4 + a.Length + 4 + b.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)unit);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), (uint)a.Length);
            a.CopyTo(body, 6);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6 + a.Length), (uint)b.Length);
            b.CopyTo(body, 10 + a.Length);
            Send('L', body);
        }

        public void Midi(int unit, long sample, ReadOnlySpan<byte> bytes)
        {
            var body = new byte[11 + bytes.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)unit);
            BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(2), sample);
            body[10] = (byte)bytes.Length;
            bytes.CopyTo(body.AsSpan(11));
            Send('M', body);
        }

        /// <summary>A stretch asked for hasn't been collected: there can't be another until it is.</summary>
        public bool Busy => asked >= 0;

        /// <summary>Ask for every loaded unit's sound from a sample on, every message for it having been sent. The helper
        /// works on it while the caller does something else; <see cref="Collect"/> has it.</summary>
        public void Ask(long start, int frames)
        {
            if (Busy)
                throw new InvalidOperationException("the last stretch asked for hasn't been collected");
            audioReady.Reset();
            if (dead)
                audioReady.Set();
            asked = start;
            var body = new byte[12];
            BinaryPrimitives.WriteInt64LittleEndian(body, start);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)frames);
            Send('R', body);
        }

        /// <summary>The answer to <see cref="Ask"/> (see <see cref="CopyUnit"/>), good until the next one, or null if it
        /// hasn't come in time; it can still be collected later.</summary>
        public byte[]? Collect(int timeoutMs)
        {
            if (!Busy || !audioReady.Wait(timeoutMs) || Interlocked.Exchange(ref audio, null) is not byte[] reply)
                return null;
            asked = -1;
            collected = reply;
            return reply;
        }

        /// <summary><see cref="Ask"/> and <see cref="Collect"/> in one.</summary>
        public byte[]? Render(long start, int frames, int timeoutMs)
        {
            Ask(start, frames);
            return Collect(timeoutMs);
        }

        /// <summary>A unit's interleaved float32 stereo in an audio reply; empty if it isn't in it.</summary>
        public static ReadOnlySpan<byte> CopyUnit(byte[] reply, int unit)
        {
            int frames = (int)BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(12));
            for (int k = 0, at = 14; k < count; k++, at += 2 + frames * 8)
                if (BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(at)) == unit)
                    return reply.AsSpan(at + 2, frames * 8);
            return default;
        }

        public void ShowWindow(int unit, bool open)
        {
            // Windows lets a program's window come to the front only if the one the player is using says so
            if (open && OperatingSystem.IsWindows() && !process.HasExited)
                AllowSetForegroundWindow(process.Id);
            var body = new byte[3];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)unit);
            body[2] = open ? (byte)1 : (byte)0;
            Send('E', body);
        }

        public void Save(int unit, string preset)
        {
            byte[] path = Encoding.UTF8.GetBytes(preset);
            var body = new byte[6 + path.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)unit);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), (uint)path.Length);
            path.CopyTo(body, 6);
            Send('S', body);
        }

        public void Dispose()
        {
            if (!dead)
                Send('Q', Array.Empty<byte>());
            outgoing.CompleteAdding();
            try
            {
                if (!process.WaitForExit(6000))
                    process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // it ended just then
            }
            dead = true;
        }

        /// <summary>For a helper that stopped answering.</summary>
        public void Kill()
        {
            dead = true;
            try
            {
                process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            audioReady.Set();
        }

        internal void Send(char type, byte[] body)
        {
            var frame = new byte[5 + body.Length];
            frame[0] = (byte)type;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1), (uint)body.Length);
            body.CopyTo(frame, 5);
            try
            {
                outgoing.Add(frame);
            }
            catch (InvalidOperationException)
            {
                // disposed
            }
        }

        private void Write()
        {
            AudioThread.Raise();        // the audio thread waits for what it passes on
            try
            {
                Stream input = process.StandardInput.BaseStream;
                foreach (byte[] frame in outgoing.GetConsumingEnumerable())
                {
                    input.Write(frame);
                    if (outgoing.Count == 0)
                        input.Flush();
                }
                input.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                dead = true;
            }
        }

        private void Read()
        {
            AudioThread.Raise();
            try
            {
                Stream output = process.StandardOutput.BaseStream;
                var head = new byte[5];
                while (Fill(output, head))
                {
                    uint length = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(1));
                    byte[] body = head[0] == 'A' && Interlocked.Exchange(ref collected, null) is byte[] again && again.Length == length
                        ? again : new byte[length];
                    if (!Fill(output, body))
                        break;
                    Take((char)head[0], body);
                }
            }
            catch (Exception ex)
            {
                log($"junimo-vst3: {ex.Message}");
            }
            dead = true;
            audioReady.Set();
        }

        private void Take(char type, byte[] body)
        {
            int unit = body.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(body) : 0;
            switch (type)
            {
                case 'H':
                    if (BinaryPrimitives.ReadUInt32LittleEndian(body) != ProtocolVersion)
                    {
                        log("junimo-vst3 speaks another protocol version: it has to be from the same release");
                        Kill();
                    }
                    started = true;
                    break;
                case 'A':
                    Interlocked.Exchange(ref audio, body);
                    audioReady.Set();
                    break;
                case 'L':
                    int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3));
                    Loaded?.Invoke(new LoadResult(unit, body[2] != 0, Encoding.UTF8.GetString(body, 7, length),
                        (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7 + length)), body[^1] != 0));
                    break;
                case 'D':
                    LatencyChanged?.Invoke(unit, (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2)));
                    break;
                case 'E':
                    Window?.Invoke(unit, body[2] != 0);
                    break;
                case 'S':
                    Saved?.Invoke(unit, body[2] != 0, Encoding.UTF8.GetString(body, 7, body.Length - 7));
                    break;
                case 'N':
                    log($"junimo-vst3: {Encoding.UTF8.GetString(body, 6, body.Length - 6)}");
                    break;
            }
        }

        /// <summary>The last helper may still be writing the log that's there: it goes on in the .old one.</summary>
        private TextWriter OpenLog(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Move(path, path + ".old", overwrite: true);
                // (Windows moves an open file only if whoever opened it allows that)
                return new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"junimo-vst3 goes without its log: {ex.Message}");
                return TextWriter.Null;
            }
        }

        private static bool Fill(Stream from, byte[] buffer)
        {
            for (int got = 0; got < buffer.Length;)
            {
                int n = from.Read(buffer, got, buffer.Length - got);
                if (n <= 0)
                    return false;
                got += n;
            }
            return true;
        }

        /// <summary>Whether this is an Apple silicon Mac, also when asked from under Rosetta.</summary>
        private static bool AppleSilicon
        {
            get
            {
                nuint size = sizeof(int);
                return sysctlbyname("hw.optional.arm64", out int has, ref size, IntPtr.Zero, 0) == 0 && has != 0;
            }
        }

        private const string SystemLibrary = "/usr/lib/libSystem.dylib";

        [DllImport(SystemLibrary)]
        private static extern int chmod(string path, int mode);

        [DllImport(SystemLibrary)]
        private static extern nint getxattr(string path, string name, IntPtr value, nuint size, uint position, int options);

        [DllImport(SystemLibrary)]
        private static extern int sysctlbyname(string name, out int value, ref nuint size, IntPtr newValue, nuint newSize);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);
    }
}

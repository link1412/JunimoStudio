using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Junimo.Engine.Output
{
    /// <summary>
    /// The Mac's own audio output, for sound that has to follow what set it off: an AudioQueue on the default device
    /// (it goes along when the player switches devices) with a few short buffers. The system says it's done with a buffer
    /// by calling back; the callback here is libdispatch's own dispatch_semaphore_signal, so no managed code ever runs on
    /// the system's audio thread, where a garbage collection would hold it up.
    /// <para>It keeps <see cref="Depth"/> buffers with the system: one more each time it runs dry, one fewer again after a
    /// calm while. The queue's own time goes on while it's dry, and left to itself it would rush through what it gets then,
    /// unheard, until it has caught up; so the next buffer is put where it can be heard (<see cref="Lost"/>).</para>
    /// </summary>
    public sealed class MacOutput : IAudioOutput
    {
        private const int MaxDepth = 16;
        private const int DeviceFrames = 256;       // per cycle of the device, at 44.1 or 48 kHz (by default it's 512)
        private const double FirstCalm = 15;        // seconds without running dry before it tries a buffer fewer
        private const double LongestCalm = 600;
        private const int Patience = 2000;          // ms without taking a buffer (it takes a moment to switch devices)

        private readonly int rate;
        private readonly int leastDepth;
        private readonly IntPtr done;               // a dispatch semaphore: counts the buffers the system is done with
        private readonly IntPtr queue;
        private readonly Queue<IntPtr> handed = new();      // with the system, the oldest first
        private readonly Stack<IntPtr> spare = new();
        private readonly double nanosPerTick;
        private readonly System.Diagnostics.Stopwatch sinceTaken = System.Diagnostics.Stopwatch.StartNew();
        private bool started, disposed;
        private double expected = -1;               // where the next buffer starts if nothing runs dry (the queue's samples)
        private double heardAt;                     // when the next buffer will be heard (nanoseconds)
        private double taken, takenBefore;          // frames the device takes before they're heard, at most (this second, the last)
        private int lost;                           // frames to leave out before the next buffer
        private bool lastSilent = true;
        private double calm, calmNeeded = FirstCalm;
        private int sinceDeviceCheck;
        private uint device, deviceFramesBefore;

        /// <param name="frames">Frames per buffer.</param>
        /// <param name="depth">Buffers to keep with the system, to begin with and at least.</param>
        public MacOutput(int rate, int frames = 256, int depth = 3)
        {
            this.rate = rate;
            Frames = frames;
            leastDepth = Depth = Math.Clamp(depth, 2, MaxDepth);
            takenBefore = 2 * frames;
            mach_timebase_info(out Timebase timebase);
            nanosPerTick = timebase.Numerator / (double)timebase.Denominator;

            var format = new StreamDescription
            {
                SampleRate = rate, Format = 0x6C70636D /* lpcm */, Flags = 1 | 8 /* float, packed */,
                BytesPerPacket = 8, FramesPerPacket = 1, BytesPerFrame = 8, Channels = 2, BitsPerChannel = 32,
            };
            IntPtr signal = NativeLibrary.GetExport(NativeLibrary.Load(SystemLibrary), "dispatch_semaphore_signal");
            done = dispatch_semaphore_create(IntPtr.Zero);
            UseShortCycles();
            int error = AudioQueueNewOutput(in format, signal, done, IntPtr.Zero, IntPtr.Zero, 0, out queue);
            for (int i = 0; error == 0 && i < MaxDepth; i++)
            {
                error = AudioQueueAllocateBuffer(queue, (uint)(frames * 8), out IntPtr buffer);
                spare.Push(buffer);
            }
            if (error != 0)
            {
                Dispose();
                throw new AudioOutputException($"the system's audio output can't be opened (error {error})");
            }
        }

        public static bool Supported => OperatingSystem.IsMacOS();

        public int Frames { get; }

        /// <summary>Buffers it keeps with the system now.</summary>
        public int Depth { get; private set; }

        public int RanDry { get; private set; }

        /// <summary>For how long in all.</summary>
        public double DryMs { get; private set; }

        /// <summary>The device's own delay included, as far as it says.</summary>
        public double DelayMs => started && heardAt > 0 ? Math.Max(0, FramesAhead * 1000 / rate) : Depth * Frames * 1000.0 / rate;

        /// <summary>Until the next buffer is heard; below zero when it's too late for that.</summary>
        private double FramesAhead => (heardAt - mach_absolute_time() * nanosPerTick) * rate / 1e9;

        /// <summary>What the system has left, less the cycle of the device it may be about to take.</summary>
        public double SlackMs => handed.Count * Frames * 1000.0 / rate - DeviceFrames / 44.1;

        public bool WaitForRoom(int timeoutMs)
        {
            while (TakeBack(0))
            {
            }
            bool waited = false;
            while (handed.Count >= Depth)
            {
                waited = true;
                if (TakeBack(timeoutMs))
                    continue;
                if (sinceTaken.ElapsedMilliseconds > Patience)
                    throw new AudioOutputException("the audio device has stopped taking sound");
                return false;
            }
            if (waited && heardAt > 0)      // it has just taken one
                taken = Math.Max(taken, FramesAhead - handed.Count * Frames);
            return true;
        }

        public int Lost()
        {
            if (started && heardAt > 0 && handed.Count == 0)
            {
                // it has used up all it had: go on where the device will be once the next buffer is made
                double late = Math.Max(taken, takenBefore) + Frames - FramesAhead;
                lost = late > 0 ? (int)Math.Ceiling(late / 64) * 64 : 0;
            }
            return lost;
        }

        public void Submit(float[] samples, bool silent)
        {
            IntPtr buffer = spare.Pop();
            Marshal.Copy(samples, 0, Marshal.ReadIntPtr(buffer, 8), Frames * 2);    // AudioQueueBuffer.mAudioData
            Marshal.WriteInt32(buffer, 16, Frames * 8);                             // .mAudioDataByteSize
            TimeStamp at;
            if (lost > 0 && expected >= 0)
            {
                var after = new TimeStamp { SampleTime = expected + lost, Flags = 1 };
                Check(AudioQueueEnqueueBufferWithParameters(queue, buffer, 0, IntPtr.Zero, 0, 0, 0, IntPtr.Zero, in after, out at));
            }
            else
                Check(AudioQueueEnqueueBufferWithParameters(queue, buffer, 0, IntPtr.Zero, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, out at));
            lost = 0;
            handed.Enqueue(buffer);
            if (!started)
            {
                if (handed.Count >= Depth)
                {
                    Check(AudioQueueStart(queue, IntPtr.Zero));
                    started = true;
                    sinceTaken.Restart();
                }
                return;
            }
            if ((at.Flags & 2) != 0)
                heardAt = at.HostTime * nanosPerTick + Frames * 1e9 / rate;
            if ((at.Flags & 1) != 0)
            {
                double gap = expected >= 0 ? at.SampleTime - expected : 0;
                expected = at.SampleTime + Frames;
                Adapt(gap > 0.5 && !(silent && lastSilent) ? gap * 1000 / rate : 0);
            }
            lastSilent = silent;
            if ((sinceDeviceCheck += Frames) >= rate)
            {
                sinceDeviceCheck = 0;
                takenBefore = taken;
                taken = 0;
                UseShortCycles();       // the player may have switched devices
            }
        }

        public void Deepen()
        {
            Depth = Math.Min(Depth + 1, MaxDepth - 1);
            calmNeeded = Math.Min(calmNeeded * 2, LongestCalm);
            calm = 0;
        }

        /// <summary>Play nothing, whatever is handed over (unattended tests on a real device).</summary>
        public void Mute() => Check(AudioQueueSetParameter(queue, 1 /* volume */, 0));

        public override string ToString()
            => FormattableString.Invariant($"AudioQueue {Depth} x {Frames} frames, ran dry {RanDry}x ({DryMs:0.0} ms)");

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            if (queue != IntPtr.Zero)
                AudioQueueDispose(queue, 1);        // at once; its buffers go with it
            dispatch_release(done);
            if (deviceFramesBefore != 0)
                Set(device, BufferFrames, deviceFramesBefore);
        }

        private bool TakeBack(int timeoutMs)
        {
            if (handed.Count == 0 || dispatch_semaphore_wait(done, dispatch_time(0, timeoutMs * 1_000_000L)) != IntPtr.Zero)
                return false;
            spare.Push(handed.Dequeue());           // it's done with them in the order it got them
            sinceTaken.Restart();
            return true;
        }

        private void Adapt(double dryMs)
        {
            if (dryMs > 0)
            {
                RanDry++;
                DryMs += dryMs;
                Deepen();
            }
            else if (Depth > leastDepth && (calm += Frames / (double)rate) > calmNeeded)
            {
                Depth--;
                calm = 0;
            }
        }

        /// <summary>The device takes its sound a cycle at a time. A process can ask for shorter cycles of its own; that's
        /// 5 ms less to wait (the game's other sound, in the same process, gets them too and doesn't mind).</summary>
        private void UseShortCycles()
        {
            uint current = Get(SystemObject, DefaultOutput);
            if (current == 0 || current == device)
                return;
            if (deviceFramesBefore != 0)
                Set(device, BufferFrames, deviceFramesBefore);
            device = current;
            deviceFramesBefore = 0;
            var address = new Address(SampleRate);
            uint size = 8;
            double deviceRate = AudioObjectGetPropertyData(device, in address, 0, IntPtr.Zero, ref size, out double r) == 0 ? r : 48000;
            uint wanted = (uint)(DeviceFrames * Math.Max(1, (int)Math.Round(deviceRate / 48000)));
            uint before = Get(device, BufferFrames);
            if (before > wanted && Set(device, BufferFrames, wanted))
                deviceFramesBefore = before;
        }

        private static void Check(int error)
        {
            if (error != 0)
                throw new AudioOutputException($"the system's audio output failed (error {error})");
        }

        /****
        ** AudioToolbox, CoreAudio, libdispatch
        ****/
        private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
        private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
        private const string SystemLibrary = "/usr/lib/libSystem.dylib";

        private const uint SystemObject = 1;
        private const uint DefaultOutput = 0x644F7574;  // dOut
        private const uint BufferFrames = 0x6673697A;   // fsiz
        private const uint SampleRate = 0x6E737274;     // nsrt

        private static uint Get(uint of, uint selector)
        {
            var address = new Address(selector);
            uint size = 4;
            return AudioObjectGetPropertyData(of, in address, 0, IntPtr.Zero, ref size, out uint value) == 0 ? value : 0;
        }

        private static bool Set(uint of, uint selector, uint value)
        {
            var address = new Address(selector);
            return AudioObjectSetPropertyData(of, in address, 0, IntPtr.Zero, 4, in value) == 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreamDescription
        {
            public double SampleRate;
            public uint Format, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, BitsPerChannel, Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TimeStamp
        {
            public double SampleTime;
            public ulong HostTime;
            public double RateScalar;
            public ulong WordClock, Smpte0, Smpte1, Smpte2;
            public uint Flags, Reserved;                // 1 the sample time is valid, 2 the host time
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct Address
        {
            public readonly uint Selector, Scope, Element;

            public Address(uint selector)
            {
                Selector = selector;
                Scope = 0x676C6F62;                     // glob
                Element = 0;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Timebase
        {
            public uint Numerator, Denominator;
        }

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueNewOutput(in StreamDescription format, IntPtr callback, IntPtr userData, IntPtr runLoop, IntPtr runLoopMode, uint flags, out IntPtr queue);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueAllocateBuffer(IntPtr queue, uint bytes, out IntPtr buffer);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueEnqueueBufferWithParameters(IntPtr queue, IntPtr buffer, uint packets, IntPtr descriptions, uint trimStart, uint trimEnd, uint parameterCount, IntPtr parameters, IntPtr startTime, out TimeStamp actualStart);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueEnqueueBufferWithParameters(IntPtr queue, IntPtr buffer, uint packets, IntPtr descriptions, uint trimStart, uint trimEnd, uint parameterCount, IntPtr parameters, in TimeStamp startTime, out TimeStamp actualStart);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueStart(IntPtr queue, IntPtr startTime);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueSetParameter(IntPtr queue, uint parameter, float value);

        [DllImport(AudioToolbox)]
        private static extern int AudioQueueDispose(IntPtr queue, byte immediate);

        [DllImport(CoreAudio)]
        private static extern int AudioObjectGetPropertyData(uint of, in Address address, uint qualifierSize, IntPtr qualifier, ref uint size, out uint value);

        [DllImport(CoreAudio)]
        private static extern int AudioObjectGetPropertyData(uint of, in Address address, uint qualifierSize, IntPtr qualifier, ref uint size, out double value);

        [DllImport(CoreAudio)]
        private static extern int AudioObjectSetPropertyData(uint of, in Address address, uint qualifierSize, IntPtr qualifier, uint size, in uint value);

        [DllImport(SystemLibrary)]
        private static extern IntPtr dispatch_semaphore_create(IntPtr value);

        [DllImport(SystemLibrary)]
        private static extern IntPtr dispatch_semaphore_wait(IntPtr semaphore, ulong timeout);

        [DllImport(SystemLibrary)]
        private static extern ulong dispatch_time(ulong when, long nanoseconds);

        [DllImport(SystemLibrary)]
        private static extern void dispatch_release(IntPtr what);

        [DllImport(SystemLibrary)]
        private static extern ulong mach_absolute_time();

        [DllImport(SystemLibrary)]
        private static extern int mach_timebase_info(out Timebase info);
    }
}

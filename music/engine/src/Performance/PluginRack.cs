using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Junimo.Engine.Mixing;
using MeltySynth;

namespace Junimo.Engine.Performance
{
    /// <summary>
    /// A VST3 instrument the player has installed (Keyscape, say), run by junimo-vst3 (music/engine/plugin, whose
    /// DESIGN.md has the protocol): one instance per unit, all in one helper process, each with the same preset. Neither
    /// the plug-in, its sounds nor the preset ship with the mod. The helper renders on the performance's 64-sample grid
    /// and takes a message at the first slice at or after its sample, as MeltySynth does, so how the renders are split
    /// never changes the sound.
    /// <para>Only what a piano plays reaches it: notes and the pedals (sustain, sostenuto, soft) and the all-notes-off
    /// resets, of its strip's channels, all on channel 1 (the instrument doesn't take the GM settings, and its strip's
    /// parts are one instrument). The strip's volume, pan and effects are the mixer's.</para>
    /// </summary>
    public sealed class PluginRack : ISourceRack
    {
        private readonly VstHost host;
        private readonly IReadOnlySet<int>[] channels;
        private long position;                          // the next sample to render

        /// <param name="channels">For each unit, the MIDI channels (0-15) of its strip.</param>
        /// <param name="offline">Headless: the instrument may wait for its samples, so the render doesn't depend on how
        /// fast it was asked for (the game plays in real time, as a DAW does).</param>
        /// <param name="pace">Headless, for an instrument that doesn't render offline (Keyscape streams its samples at
        /// its own pace): never faster than this many times real time; 0, as fast as it goes.</param>
        public PluginRack(string hostPath, string pluginPath, string presetPath, IReadOnlyList<IEnumerable<int>> channels,
                          bool offline = false, double pace = 0, Action<string>? log = null)
        {
            log ??= Console.Error.WriteLine;
            this.channels = channels.Select(c => (IReadOnlySet<int>)c.ToHashSet()).ToArray();
            host = new VstHost(hostPath, ExactClock.Rate, offline, pace, log);
            using var done = new SemaphoreSlim(0);
            string? failed = null;
            host.Loaded += r =>
            {
                if (!r.Ok)
                    failed = r.Name;
                log($"junimo-vst3: {r.Name} on unit {r.Unit}{(r.Audible ? "" : " (silent)")}"
                    + (r.Latency > 0 ? $"; its sound comes {r.Latency} samples after the other strips'" : ""));
                done.Release();
            };
            for (int unit = 0; unit < this.channels.Length; unit++)
            {
                host.Load(unit, pluginPath, presetPath);
                for (int waited = 0; !done.Wait(200); waited += 200)
                    if (!host.Alive || waited > 120_000)
                    {
                        host.Kill();
                        throw new InvalidOperationException("junimo-vst3 didn't load the instrument");
                    }
                if (failed != null)
                {
                    host.Dispose();
                    throw new InvalidOperationException($"junimo-vst3: {failed}");
                }
            }
        }

        public int Count => channels.Length;
        public int Grid => 64;

        /// <summary>Whether a piano hears this message, and what it is on its channel 1.</summary>
        public static bool Takes(byte[] bytes, IReadOnlySet<int> channels, out byte status)
        {
            status = 0;
            if (bytes.Length < 2 || bytes.Length > 3 || bytes[0] < 0x80 || bytes[0] >= 0xF0 || !channels.Contains(bytes[0] & 15))
                return false;
            int kind = bytes[0] & 0xF0;
            bool takes = kind is 0x80 or 0x90
                         || kind == 0xB0 && bytes.Length == 3 && bytes[1] is 64 or 66 or 67 or 120 or 123;
            status = (byte)kind;
            return takes;
        }

        public void Send(int unit, TimedMessage m)
        {
            if (!Takes(m.Bytes, channels[unit], out byte status))
                return;
            Span<byte> bytes = stackalloc byte[3];
            bytes[0] = status;
            for (int i = 1; i < m.Bytes.Length; i++)
                bytes[i] = m.Bytes[i];
            host.Midi(unit, m.Sample, bytes.Slice(0, m.Bytes.Length));
        }

        public void Render(int frames, double[][] left, double[][] right)
        {
            Ask(frames);
            Collect(frames, left, right);
        }

        /// <summary>Set the instrument to work on the next frames, every message for them having been sent.</summary>
        internal void Ask(int frames)
        {
            host.Ask(position, frames);
            position += frames;
        }

        /// <summary>What <see cref="Ask"/> set it to work on.</summary>
        internal void Collect(int frames, double[][] left, double[][] right)
        {
            byte[] reply = host.Collect(60_000) ?? throw new InvalidOperationException("junimo-vst3 stopped answering");
            for (int k = 0; k < Count; k++)
            {
                ReadOnlySpan<byte> audio = VstHost.CopyUnit(reply, k);
                for (int f = 0; f < frames; f++)
                {
                    left[k][f] = audio.IsEmpty ? 0 : BinaryPrimitives.ReadSingleLittleEndian(audio.Slice(8 * f));
                    right[k][f] = audio.IsEmpty ? 0 : BinaryPrimitives.ReadSingleLittleEndian(audio.Slice(8 * f + 4));
                }
            }
        }

        public void Dispose() => host.Dispose();
    }

    /// <summary>An instrument for some of a mix's strips.</summary>
    /// <param name="Host">The junimo-vst3 program.</param>
    /// <param name="Plugin">The .vst3.</param>
    /// <param name="Preset">Its patch, or "".</param>
    /// <param name="Strips">The strips' names.</param>
    public sealed record PluginPart(string Host, string Plugin, string Preset, IReadOnlyCollection<string> Strips);

    /// <summary>
    /// Some strips on the player's own instruments (a <see cref="PluginRack"/> each, all at work at once), the rest on the
    /// open source (a MeltySynth each): say the piano on Keyscape, the drums on a sampler and the rest on the mod's
    /// SoundFont. They all take messages on the same 64-sample grid, so the strips stay in step to the sample.
    /// </summary>
    public sealed class SplitRack : ISourceRack
    {
        private readonly PluginRack?[] plugins;
        private readonly ISourceRack? open;
        private readonly (int Rack, int Unit)[] map;                // of each strip; after the plug-ins' racks, the open one
        private readonly (double[][] Left, double[][] Right)[] output;  // of each rack

        public SplitRack(MixSettings mix, SoundFont font, string hostPath, string pluginPath, string presetPath,
                         IEnumerable<string> pluginStrips, bool offline = false, double pace = 0)
            : this(mix, font, new[] { new PluginPart(hostPath, pluginPath, presetPath, pluginStrips.ToList()) }, offline, pace)
        {
        }

        public SplitRack(MixSettings mix, SoundFont font, IReadOnlyList<PluginPart> parts, bool offline = false, double pace = 0)
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            var unknown = parts.SelectMany(p => p.Strips).Except(mix.Strips.Select(s => s.Name), names).ToList();
            if (unknown.Count > 0)
                throw new ArgumentException($"the mix has no strip {string.Join(", ", unknown)} (it has {string.Join(", ", mix.Strips.Select(s => s.Name))})");
            var channels = Enumerable.Range(0, parts.Count + 1).Select(_ => new List<IEnumerable<int>>()).ToArray();
            map = new (int, int)[mix.Strips.Count];
            for (int s = 0; s < mix.Strips.Count; s++)
            {
                int rack = 0;
                while (rack < parts.Count && !parts[rack].Strips.Contains(mix.Strips[s].Name, names))
                    rack++;
                map[s] = (rack, channels[rack].Count);
                channels[rack].Add(mix.Strips[s].Channels);
            }
            output = channels.Select(c => (new double[c.Count][], new double[c.Count][])).ToArray();
            plugins = new PluginRack?[parts.Count];
            try
            {
                for (int k = 0; k < parts.Count; k++)
                    if (channels[k].Count > 0)
                        plugins[k] = new PluginRack(parts[k].Host, parts[k].Plugin, parts[k].Preset, channels[k], offline, pace);
            }
            catch
            {
                Dispose();
                throw;
            }
            if (channels[^1].Count > 0)
                open = new MeltyRack(font, channels[^1].Count);
        }

        public int Count => map.Length;
        public int Grid => 64;

        public void Send(int unit, TimedMessage m)
        {
            (int rack, int k) = map[unit];
            if (rack < plugins.Length)
                plugins[rack]!.Send(k, m);
            else
                open!.Send(k, m);
        }

        public void Render(int frames, double[][] left, double[][] right)
        {
            for (int s = 0; s < map.Length; s++)
            {
                (int rack, int k) = map[s];
                output[rack].Left[k] = left[s];
                output[rack].Right[k] = right[s];
            }
            foreach (PluginRack? plugin in plugins)
                plugin?.Ask(frames);
            open?.Render(frames, output[^1].Left, output[^1].Right);
            for (int k = 0; k < plugins.Length; k++)
                plugins[k]?.Collect(frames, output[k].Left, output[k].Right);
        }

        public void Dispose()
        {
            foreach (PluginRack? plugin in plugins)
                plugin?.Dispose();
            open?.Dispose();
        }
    }
}

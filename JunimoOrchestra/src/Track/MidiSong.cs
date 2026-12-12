using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace JunimoOrchestra.Track
{
    /// <summary>One note of a song, in seconds from the song's start.</summary>
    internal readonly record struct SongNote(double Start, double Length, int Key, int Velocity);

    /// <summary>What one instrument plays: the notes of one channel of one track under one program.</summary>
    internal sealed class SongPart
    {
        /// <summary>Stable for the same file: track, channel and program.</summary>
        public int Id;
        public int Channel;      // 0-15, 9 = drums
        public int Bank;         // 0, or 128 for a drum kit
        public int Program;
        public int Reverb = 40;
        public int Pan = 64;
        public string Name = "";
        public readonly List<SongNote> Notes = new();

        /// <summary>Channel volume × expression as it changes: (seconds, 0-127).</summary>
        public readonly List<(double Time, int Volume)> Volumes = new();

        public bool IsDrums => this.Channel == MidiSong.DrumChannel;

        /// <summary>The loudest the channel gets over a stretch. A block has one volume, so it takes the top: files often
        /// start a note silent and swell it with the expression pedal.</summary>
        public int PeakVolume(double from, double to)
        {
            int volume = 100;
            int? peak = null;
            foreach ((double at, int v) in this.Volumes)
            {
                if (at > to + 1e-6)
                    break;
                if (at <= from + 1e-6)
                    volume = v;
                else
                    peak = Math.Max(peak ?? v, v);
            }
            return Math.Max(volume, peak ?? 0);
        }
    }

    /// <summary>A standard MIDI file as parts, with its beats and tempo (all times in seconds). Sustain pedal is folded
    /// into the note lengths, since a block has no pedal.</summary>
    internal sealed class MidiSong
    {
        public const int DrumChannel = 9;
        private const int MaxBytes = 4 * 1024 * 1024;
        private static readonly int[] DrumKits = { 0, 8, 16, 24, 25, 32, 40, 48, 56 };

        public readonly List<SongPart> Parts = new();

        /// <summary>Where each quarter note falls; bars restart the count, so a short last beat of a bar is kept.</summary>
        public readonly List<double> Beats = new();

        /// <summary>For each bar, the index of its first beat in <see cref="Beats"/>.</summary>
        public readonly List<int> Bars = new();

        /// <summary>(seconds, BPM) at each tempo change; the first is at 0.</summary>
        public readonly List<(double Time, int Tempo)> Tempos = new();

        /// <summary>When the last note ends.</summary>
        public double Length;

        public int TempoAt(double time)
        {
            int tempo = 120;
            foreach ((double at, int bpm) in this.Tempos)
            {
                if (at > time + 1e-6)
                    break;
                tempo = bpm;
            }
            return tempo;
        }

        /// <summary>The bar (index into <see cref="Bars"/>) holding the first note: what players count as bar 1.</summary>
        public int FirstBar()
        {
            if (this.Parts.Count == 0)
                return 0;
            double first = this.Parts.Min(p => p.Notes[0].Start);
            int bar = 0;
            for (int i = 0; i < this.Bars.Count; i++)
                if (this.Beats[this.Bars[i]] <= first + 1e-6)
                    bar = i;
            return bar;
        }

        public static MidiSong Load(string path)
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes)
                throw new InvalidDataException("file too large");
            return Parse(File.ReadAllBytes(path));
        }

        private readonly record struct Event(long Tick, int Track, int Order, byte Status, byte A, byte B);

        public static MidiSong Parse(byte[] data)
        {
            int pos = IndexOf(data, "MThd");
            if (pos < 0 || pos + 14 > data.Length)
                throw new InvalidDataException("not a MIDI file");
            int headerLength = Int32(data, pos + 4);
            int trackCount = Int16(data, pos + 10);
            int division = Int16(data, pos + 12);
            if (headerLength < 6 || division == 0)
                throw new InvalidDataException("bad MIDI header");
            pos += 8 + headerLength;

            var events = new List<Event>();
            var tempos = new List<(long Tick, int Micros)>();
            var signatures = new List<(long Tick, int Num, int Den)>();
            var names = new Dictionary<int, string>();
            long endTick = 0;

            int track = 0;
            while (track < trackCount && pos + 8 <= data.Length)
            {
                bool isTrack = Encoding.ASCII.GetString(data, pos, 4) == "MTrk";
                int length = Int32(data, pos + 4);
                pos += 8;
                if (length < 0)
                    throw new InvalidDataException("bad chunk length");
                int end = (int)Math.Min((long)data.Length, (long)pos + length);
                if (!isTrack)
                {
                    pos = end;
                    continue;
                }
                long tick = 0;
                byte running = 0;
                int order = 0;
                while (pos < end)
                {
                    tick += Variable(data, ref pos, end);
                    if (pos >= end)
                        break;
                    byte status = data[pos];
                    if (status >= 0x80)
                        pos++;
                    else if (running != 0)
                        status = running;
                    else
                        throw new InvalidDataException("data byte without a status");

                    if (status == 0xFF)
                    {
                        if (pos >= end)
                            break;
                        byte type = data[pos++];
                        int size = (int)Variable(data, ref pos, end);
                        if (size < 0 || pos + size > end)
                            break;
                        if (type == 0x51 && size == 3)
                            tempos.Add((tick, (data[pos] << 16) | (data[pos + 1] << 8) | data[pos + 2]));
                        else if (type == 0x58 && size >= 2 && data[pos] > 0 && data[pos + 1] < 8)
                            signatures.Add((tick, data[pos], 1 << data[pos + 1]));
                        else if (type == 0x03 && size > 0 && !names.ContainsKey(track))
                            names[track] = Text(data, pos, size);
                        pos += size;
                        running = 0;
                    }
                    else if (status == 0xF0 || status == 0xF7)
                    {
                        int size = (int)Variable(data, ref pos, end);
                        pos = (int)Math.Min((long)end, (long)pos + Math.Max(0, size));
                        running = 0;
                    }
                    else if (status >= 0xF0)
                    {
                        throw new InvalidDataException("unexpected system message");
                    }
                    else
                    {
                        running = status;
                        int size = (status & 0xF0) is 0xC0 or 0xD0 ? 1 : 2;
                        if (pos + size > end)
                            break;
                        byte a = data[pos];
                        byte b = size == 2 ? data[pos + 1] : (byte)0;
                        pos += size;
                        events.Add(new Event(tick, track, order++, status, (byte)(a & 0x7F), (byte)(b & 0x7F)));
                    }
                    endTick = Math.Max(endTick, tick);
                }
                pos = end;
                track++;
            }

            events.Sort((x, y) => x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick)
                : x.Track != y.Track ? x.Track.CompareTo(y.Track) : x.Order.CompareTo(y.Order));

            var song = new MidiSong();
            Func<long, double> seconds = TimeMap(division, tempos, song);
            ReadNotes(song, events, names, endTick, seconds);
            if ((division & 0x8000) != 0)
                division = 480;    // timed in frames: beats are only a way to cut it
            ReadBeats(song, division, signatures, endTick, seconds);
            return song;
        }

        private static Func<long, double> TimeMap(int division, List<(long Tick, int Micros)> tempos, MidiSong song)
        {
            if ((division & 0x8000) != 0)
            {
                int frames = -(sbyte)(division >> 8), perFrame = division & 0xFF;
                if (frames <= 0 || perFrame == 0)
                    throw new InvalidDataException("bad time division");
                song.Tempos.Add((0, 120));
                return tick => tick / (double)(frames * perFrame);
            }

            var points = new List<(long Tick, double Time, int Micros)> { (0, 0, 500000) };
            foreach ((long tick, int micros) in tempos.OrderBy(t => t.Tick))
            {
                if (micros <= 0)
                    continue;
                (long t0, double s0, int m0) = points[^1];
                double at = s0 + (tick - t0) * (m0 / 1e6) / division;
                if (tick == t0)
                    points[^1] = (tick, s0, micros);
                else
                    points.Add((tick, at, micros));
            }
            foreach ((long _, double time, int micros) in points)
                song.Tempos.Add((time, (int)Math.Round(60e6 / micros)));

            return tick =>
            {
                int lo = 0, hi = points.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (points[mid].Tick <= tick)
                        lo = mid;
                    else
                        hi = mid - 1;
                }
                (long t0, double s0, int micros) = points[lo];
                return s0 + (tick - t0) * (micros / 1e6) / division;
            };
        }

        private sealed class ChannelState
        {
            public int Program, Volume = 100, Expression = 127, Pan = 64, Reverb = 40;
            public bool Pedal;
        }

        private sealed class Sounding
        {
            public SongPart Part = null!;
            public long Start;
            public int Velocity;
            public bool Released;    // key up, held by the pedal
        }

        private static void ReadNotes(MidiSong song, List<Event> events, Dictionary<int, string> names, long endTick, Func<long, double> seconds)
        {
            var channels = Enumerable.Range(0, 16).Select(_ => new ChannelState()).ToArray();
            var sounding = new Dictionary<(int Channel, int Key), Sounding>();
            var parts = new Dictionary<int, SongPart>();
            var volumes = Enumerable.Range(0, 16).Select(_ => new List<(double, int)>()).ToArray();

            void Finish(int channel, int key, long tick)
            {
                if (!sounding.Remove((channel, key), out Sounding? s))
                    return;
                double start = seconds(s.Start), length = seconds(tick) - start;
                if (length > 0.001)
                    s.Part.Notes.Add(new SongNote(start, length, key, s.Velocity));
            }

            foreach (Event e in events)
            {
                int channel = e.Status & 0x0F;
                ChannelState state = channels[channel];
                switch (e.Status & 0xF0)
                {
                    case 0x90 when e.B > 0:
                    {
                        Finish(channel, e.A, e.Tick);
                        bool drums = channel == DrumChannel;
                        int program = drums && !DrumKits.Contains(state.Program) ? 0 : state.Program;
                        int id = e.Track * 16 * 128 + channel * 128 + program;
                        if (!parts.TryGetValue(id, out SongPart? part))
                        {
                            parts[id] = part = new SongPart
                            {
                                Id = id,
                                Channel = channel,
                                Bank = drums ? 128 : 0,
                                Program = program,
                                Pan = state.Pan,
                                Reverb = state.Reverb,
                                Name = names.TryGetValue(e.Track, out string? name) ? name : ""
                            };
                        }
                        sounding[(channel, e.A)] = new Sounding { Part = part, Start = e.Tick, Velocity = e.B };
                        break;
                    }
                    case 0x80:
                    case 0x90:    // velocity 0: a note off
                        if (sounding.TryGetValue((channel, e.A), out Sounding? held))
                        {
                            if (state.Pedal && channel != DrumChannel)
                                held.Released = true;
                            else
                                Finish(channel, e.A, e.Tick);
                        }
                        break;
                    case 0xC0:
                        state.Program = e.A;
                        break;
                    case 0xB0:
                        switch (e.A)
                        {
                            case 7:
                                state.Volume = e.B;
                                volumes[channel].Add((seconds(e.Tick), state.Volume * state.Expression / 127));
                                break;
                            case 11:
                                state.Expression = e.B;
                                volumes[channel].Add((seconds(e.Tick), state.Volume * state.Expression / 127));
                                break;
                            case 10: state.Pan = e.B; break;
                            case 91: state.Reverb = e.B; break;
                            case 64:
                                state.Pedal = e.B >= 64;
                                if (!state.Pedal)
                                    foreach (int key in sounding.Where(p => p.Key.Channel == channel && p.Value.Released).Select(p => p.Key.Key).ToList())
                                        Finish(channel, key, e.Tick);
                                break;
                        }
                        break;
                }
            }
            foreach ((int channel, int key) in sounding.Keys.ToList())
                Finish(channel, key, endTick);

            foreach (SongPart part in parts.Values.Where(p => p.Notes.Count > 0).OrderBy(p => p.Id))
            {
                part.Notes.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Key.CompareTo(b.Key));
                part.Volumes.AddRange(volumes[part.Channel]);
                song.Parts.Add(part);
                song.Length = Math.Max(song.Length, part.Notes.Max(n => n.Start + n.Length));
            }
        }

        private static void ReadBeats(MidiSong song, int division, List<(long Tick, int Num, int Den)> signatures, long endTick, Func<long, double> seconds)
        {
            signatures.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            long bar = 0;
            int num = 4, den = 4, next = 0;
            while (bar <= endTick && song.Beats.Count < 100_000)
            {
                while (next < signatures.Count && signatures[next].Tick <= bar)
                {
                    (_, num, den) = signatures[next];
                    next++;
                }
                long length = Math.Max(1, (long)num * division * 4 / den);
                song.Bars.Add(song.Beats.Count);
                for (long beat = 0; beat < length; beat += division)
                    song.Beats.Add(seconds(bar + beat));
                bar += length;
            }
            song.Beats.Add(seconds(bar));    // the end of the last bar
        }

        private static string Text(byte[] data, int pos, int size)
        {
            // track names are in whatever the sequencer's machine used; keep them only when they read as UTF-8
            try
            {
                return new UTF8Encoding(false, true).GetString(data, pos, size).Trim('\0', ' ');
            }
            catch (DecoderFallbackException)
            {
                return "";
            }
        }

        private static long Variable(byte[] data, ref int pos, int end)
        {
            long value = 0;
            for (int i = 0; i < 4 && pos < end; i++)
            {
                byte b = data[pos++];
                value = (value << 7) | (uint)(b & 0x7F);
                if (b < 0x80)
                    break;
            }
            return value;
        }

        private static int IndexOf(byte[] data, string tag)
        {
            for (int i = 0; i + 4 <= data.Length && i < 4096; i++)
                if (data[i] == tag[0] && data[i + 1] == tag[1] && data[i + 2] == tag[2] && data[i + 3] == tag[3])
                    return i;
            return -1;
        }

        private static int Int16(byte[] d, int p) => (d[p] << 8) | d[p + 1];

        private static int Int32(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];
    }
}

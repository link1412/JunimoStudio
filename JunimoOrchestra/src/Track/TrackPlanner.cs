using System;
using System.Collections.Generic;
using System.Linq;

namespace JunimoOrchestra.Track
{
    /// <summary>A note in a planned block: seconds after the block is set off.</summary>
    internal readonly record struct PlannedNote(int Pitch, double Delay, double Length, int Velocity);

    internal sealed class PlannedBlock
    {
        public Tile Tile;
        public SongPart Part = null!;
        /// <summary>The route tile whose step sets it off (its index in the route, and the tile).</summary>
        public int Step;
        public Tile From;
        public int Tempo;
        public int Volume;
        public readonly List<PlannedNote> Notes = new();
    }

    /// <summary>How much a block holds. Fine: one note where there's room for it; Medium: a beat of a part; Coarse: a bar.</summary>
    internal enum Grain { Fine, Medium, Coarse }

    internal sealed class TrackPlan
    {
        public readonly List<PlannedBlock> Blocks = new();

        public double SecondsPerTile;
        public int RouteTiles;

        /// <summary>Track tiles the whole song would take at this speed.</summary>
        public int NeededTiles;

        /// <summary>Seconds of the song (from the start bar) the track holds, and the whole of it.</summary>
        public double Covered, Duration;

        /// <summary>Parts left out, and notes there was no room for.</summary>
        public readonly List<SongPart> Dropped = new();
        public int LostNotes;
    }

    /// <summary>
    /// Lays a song along a track. The runner reaches route tile i at i × the time a tile takes; a block straight across
    /// from that tile is set off then (by that step alone, so stretches of track may lie close), and its notes wait in it
    /// for their moment, so the shape of the track needn't follow the music. A block holds one part's notes of one
    /// stretch (the shortest its <see cref="Grain"/> and the room allow), and lies beside the latest free tile reached
    /// before its first note. Fine starts from a block a sound (a note or a chord), then stands a chord's notes in a
    /// column out from the track, and moves what is still shared to whatever tiles are left.
    /// </summary>
    internal static class TrackPlanner
    {
        /// <summary>Tiles run before the music starts, to get going.</summary>
        public const int LeadTiles = 3;

        /// <summary>A block should be passed at most this long before its first note.</summary>
        private const double MaxWait = 2.5, RelaxedWait = 8;

        private const int MaxNotesPerBlock = 64;    // BlockSettings.MaxNotes
        private const double Epsilon = 1e-6;

        /// <summary>How far out from its track tile a block can stand.</summary>
        public const int MaxDepth = 4;

        /// <summary>Notes starting this close together are one sound: a chord, however loosely played.</summary>
        private const double OneSoundWithin = 0.05;

        /// <summary>A note moved out of a crowded block waits at most this long in its own.</summary>
        private const double SplitWait = 1.0;

        /// <summary>A stretch of one sound; the others are in beats, and a negative number counts bars.</summary>
        private const int OneSound = 0;

        private static int[] Stretches(Grain grain) => grain switch
        {
            Grain.Fine => new[] { OneSound, 1, 2, -1, -2 },
            Grain.Medium => new[] { 1, 2, -1, -2 },
            _ => new[] { -1, -2 }
        };

        /// <summary>A tile a block could go on; the slots of the track tiles that could set it off share it.</summary>
        private sealed class Cell
        {
            public bool Taken;
        }

        private sealed class Slot
        {
            public Tile Tile, From;
            public int Step, Side;    // side: -1 left of the runner, +1 right
            public int Depth;         // tiles out from the track
            public double Time;       // in song seconds when she reaches the step
            public Cell Cell = null!;

            /// <summary>Which way it lies from its track tile.</summary>
            public (int X, int Y) Way => (Math.Sign(this.Tile.X - this.From.X), Math.Sign(this.Tile.Y - this.From.Y));
        }

        private sealed record Item(SongPart Part, int Priority, double Start, double Deadline, List<SongNote> Notes);

        /// <param name="route">The track from its start.</param>
        /// <param name="isTrack">Any track tile, this route's or another's.</param>
        /// <param name="isFree">Whether a block can be put on a tile.</param>
        /// <param name="parts">The parts to play, most important first.</param>
        public static TrackPlan Plan(MidiSong song, IReadOnlyList<Tile> route, Func<Tile, bool> isTrack, Func<Tile, bool> isFree,
            IReadOnlyList<SongPart> parts, double secondsPerTile, Grain grain = Grain.Fine)
        {
            var plan = new TrackPlan { SecondsPerTile = secondsPerTile, RouteTiles = route.Count };
            double from = From(song);
            double last = Length(song, parts);
            plan.Duration = last;
            plan.NeededTiles = TilesFor(last, secondsPerTile);

            List<Slot> slots = Slots(route, isTrack, isFree, secondsPerTile);
            List<Slot> near = slots.Where(s => s.Depth == 1).ToList();    // what a block goes on; further out is for splitting
            double end = Math.Max(0, (route.Count - 1 - LeadTiles) * secondsPerTile);
            plan.Covered = Math.Min(end, last);
            if (near.Count == 0 || parts.Count == 0)
                return plan;

            // all the parts if they fit, waiting a little and then longer; then without the least important ones
            for (int count = parts.Count; count > 0; count--)
            {
                foreach (double wait in new[] { MaxWait, RelaxedWait })
                {
                    foreach (int stretch in Stretches(grain))
                    {
                        List<Item> items = Items(song, parts.Take(count).ToList(), from, end, stretch);
                        if (Lay(plan, song, from, near, items, wait, keepGoing: false))
                        {
                            plan.Dropped.AddRange(parts.Skip(count));
                            if (grain == Grain.Fine)
                                Split(plan, slots);
                            return plan;
                        }
                    }
                }
            }

            // not even one part fits: place what can be placed
            plan.Dropped.AddRange(parts.Skip(1));
            Lay(plan, song, from, near, Items(song, parts.Take(1).ToList(), from, end, -1), RelaxedWait, keepGoing: true);
            return plan;
        }

        /// <summary>Give the notes sharing a block one each. Those sounding with its first stand in a column out from the
        /// same track tile, lowest nearest; the others, and what the column has no room for, go to free tiles passed
        /// shortly before they sound, for as long as there are any.</summary>
        private static void Split(TrackPlan plan, List<Slot> slots)
        {
            double Passed(PlannedBlock block) => (block.Step - LeadTiles) * plan.SecondsPerTile;    // in song seconds

            static void Move(TrackPlan plan, PlannedBlock block, PlannedNote note, double time, Slot slot)
            {
                slot.Cell.Taken = true;
                block.Notes.Remove(note);
                PlannedBlock own = On(slot, block.Part, block.Tempo, block.Volume);
                own.Notes.Add(note with { Delay = Math.Max(0, time - slot.Time) });
                plan.Blocks.Add(own);
            }

            ILookup<int, Slot> ofStep = slots.ToLookup(s => s.Step);
            var spare = new List<(PlannedBlock Block, PlannedNote Note, double Time)>();
            foreach (PlannedBlock block in plan.Blocks.Where(b => b.Notes.Count > 1).OrderBy(Passed).ToList())
            {
                List<PlannedNote> notes = block.Notes.OrderBy(n => n.Delay).ThenBy(n => n.Pitch).ToList();
                block.Notes.Clear();
                block.Notes.AddRange(notes);

                (int X, int Y) way = (Math.Sign(block.Tile.X - block.From.X), Math.Sign(block.Tile.Y - block.From.Y));
                List<Slot> column = ofStep[block.Step].OrderByDescending(s => s.Way == way).ThenBy(s => s.Depth).ToList();
                foreach (PlannedNote note in notes.Skip(1))
                {
                    double time = Passed(block) + note.Delay;
                    Slot? slot = note.Delay - notes[0].Delay <= OneSoundWithin ? column.Find(s => !s.Cell.Taken) : null;
                    if (slot != null)
                        Move(plan, block, note, time, slot);
                    else
                        spare.Add((block, note, time));
                }
            }

            int reached = 0;    // slots passed by the time the note sounds (both are in order of time)
            foreach ((PlannedBlock block, PlannedNote note, double time) in spare.OrderBy(s => s.Time))
            {
                while (reached < slots.Count && slots[reached].Time <= time + Epsilon)
                    reached++;
                Slot? best = null;    // the latest step, and the nearest tile to the track there
                for (int i = reached - 1; i >= 0 && slots[i].Time >= time - SplitWait - Epsilon; i--)
                {
                    if (best != null && slots[i].Step != best.Step)
                        break;
                    if (!slots[i].Cell.Taken && (best == null || slots[i].Depth < best.Depth))
                        best = slots[i];
                }
                if (best != null)
                    Move(plan, block, note, time, best);
            }
        }

        private static PlannedBlock On(Slot slot, SongPart part, int tempo, int volume)
            => new() { Tile = slot.Tile, Step = slot.Step, From = slot.From, Part = part, Tempo = tempo, Volume = volume };

        /// <summary>Where the music starts, in song seconds: the bar of the first note, so a file's empty bars are skipped.</summary>
        public static double From(MidiSong song) => song.Bars.Count > 0 ? song.Beats[song.Bars[song.FirstBar()]] : 0;

        /// <summary>Seconds from there to the last of these parts' notes.</summary>
        public static double Length(MidiSong song, IEnumerable<SongPart> parts)
        {
            double from = From(song);
            return parts.SelectMany(p => p.Notes).Select(n => n.Start - from).DefaultIfEmpty(0).Max();
        }

        /// <summary>The track tiles that hold so many seconds of music at so many seconds a tile.</summary>
        public static int TilesFor(double seconds, double secondsPerTile)
            => (int)Math.Ceiling(seconds / secondsPerTile - Epsilon) + LeadTiles + 1;

        /// <summary>Every free tile straight across from a track tile: beside it, and further out to the sides of the way
        /// she's going, as far as other track. In order of time, then of distance.</summary>
        private static List<Slot> Slots(IReadOnlyList<Tile> route, Func<Tile, bool> isTrack, Func<Tile, bool> isFree,
            double secondsPerTile)
        {
            var slots = new List<Slot>();
            var cells = new Dictionary<Tile, Cell>();
            // not beside the first tile: she may be standing on it
            for (int i = 1; i < route.Count; i++)
            {
                Tile at = route[i], before = route[i - 1];
                (int dx, int dy) = (at.X - before.X, at.Y - before.Y);
                var ways = at.Neighbours().Select(n => (X: n.X - at.X, Y: n.Y - at.Y)).ToList();
                var ended = new bool[ways.Count];
                for (int depth = 1; depth <= MaxDepth; depth++)
                {
                    for (int w = 0; w < ways.Count; w++)
                    {
                        (int wx, int wy) = ways[w];
                        var tile = new Tile(at.X + wx * depth, at.Y + wy * depth);
                        ended[w] |= isTrack(tile);
                        if (ended[w] || (depth > 1 && wx * dx + wy * dy != 0) || !isFree(tile))
                            continue;
                        if (!cells.TryGetValue(tile, out Cell? cell))
                            cells[tile] = cell = new Cell();
                        slots.Add(new Slot
                        {
                            Tile = tile, From = at, Step = i, Depth = depth, Cell = cell,
                            Side = Math.Sign(dx * wy - dy * wx), Time = (i - LeadTiles) * secondsPerTile
                        });
                    }
                }
            }
            return slots;
        }

        private static List<Item> Items(MidiSong song, IReadOnlyList<SongPart> parts, double from, double end, int stretch)
        {
            // where the stretches begin, in song seconds
            var cuts = new List<double>();
            if (stretch == OneSound)
            {
                foreach (double t in parts.SelectMany(p => p.Notes).Select(n => n.Start - from).OrderBy(t => t))
                {
                    if (cuts.Count == 0 || t > cuts[^1] + OneSoundWithin)
                        cuts.Add(t);
                }
            }
            else if (stretch > 0)
            {
                for (int b = 0; b < song.Beats.Count; b += stretch)
                    cuts.Add(song.Beats[b] - from);
            }
            else
            {
                for (int b = 0; b < song.Bars.Count; b -= stretch)
                    cuts.Add(song.Beats[song.Bars[b]] - from);
            }

            var items = new List<Item>();
            int priority = 0;
            foreach (SongPart part in parts)
            {
                int cut = 0;
                Item? item = null;
                foreach (SongNote n in part.Notes)
                {
                    double t = n.Start - from;
                    if (t < -Epsilon || t > end + Epsilon)
                        continue;
                    bool next = false;
                    while (cut + 1 < cuts.Count && t >= cuts[cut + 1] - Epsilon)
                    {
                        cut++;
                        next = true;
                    }
                    if (item == null || next || item.Notes.Count >= MaxNotesPerBlock)
                        items.Add(item = new Item(part, priority, cuts.Count > 0 ? Math.Max(0, cuts[cut]) : 0, t, new List<SongNote>()));
                    item.Notes.Add(n);
                }
                priority++;
            }
            items.Sort((a, b) => a.Deadline != b.Deadline ? a.Deadline.CompareTo(b.Deadline) : a.Priority.CompareTo(b.Priority));
            return items;
        }

        /// <summary>Give each item the latest free slot reached before its first note; false (and nothing laid) if one has
        /// none and we aren't to carry on without it.</summary>
        private static bool Lay(TrackPlan plan, MidiSong song, double from, List<Slot> slots, List<Item> items, double wait, bool keepGoing)
        {
            foreach (Slot slot in slots)
                slot.Cell.Taken = false;
            var laid = new List<PlannedBlock>();
            int lost = 0, upTo = 0;
            foreach (Item item in items)
            {
                while (upTo < slots.Count && slots[upTo].Time <= item.Deadline + Epsilon)
                    upTo++;
                int side = item.Priority % 2 == 0 ? -1 : 1;
                Slot? best = null;
                for (int i = upTo - 1; i >= 0; i--)
                {
                    Slot s = slots[i];
                    if (s.Time < item.Deadline - wait - Epsilon || (best != null && s.Step != best.Step))
                        break;
                    if (s.Cell.Taken)
                        continue;
                    if (best == null || s.Side == side)
                        best = s;
                    if (best.Side == side)
                        break;
                }
                if (best == null)
                {
                    if (!keepGoing)
                        return false;
                    lost += item.Notes.Count;
                    continue;
                }
                best.Cell.Taken = true;
                PlannedBlock block = On(best, item.Part, song.TempoAt(item.Start + from),
                    item.Part.PeakVolume(item.Deadline + from, item.Notes.Max(n => n.Start + n.Length)));
                foreach (SongNote n in item.Notes)
                    block.Notes.Add(new PlannedNote(n.Key, Math.Max(0, n.Start - from - best.Time), n.Length, n.Velocity));
                laid.Add(block);
            }
            plan.Blocks.AddRange(laid);
            plan.LostNotes = lost;
            return true;
        }

        /// <summary>Parts, most important first: the ones a file calls a melody, then drums, bass, and the busiest.</summary>
        public static List<SongPart> Ranked(IEnumerable<SongPart> parts)
        {
            static int Rank(SongPart p)
            {
                string name = p.Name.ToLowerInvariant();
                if (new[] { "melody", "vocal", "lead", "主旋律", "旋律" }.Any(name.Contains))
                    return 0;
                if (p.IsDrums)
                    return 1;
                return p.Program is >= 32 and < 40 ? 2 : 3;
            }
            return parts.OrderBy(Rank).ThenByDescending(p => p.Notes.Count).ThenBy(p => p.Id).ToList();
        }
    }
}

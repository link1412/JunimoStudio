using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JunimoOrchestra.Track;
using Xunit;

namespace JunimoOrchestra.Tests
{
    public class TrackTests
    {
        private const double Spt = 0.2;

        /****
        ** MIDI
        ****/
        /// <summary>A format 1 file at 480 ticks a quarter: one track per list of (tick, bytes).</summary>
        private static byte[] Smf(params List<(int Tick, byte[] Bytes)>[] tracks)
        {
            var file = new List<byte> { (byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6, 0, 1, 0, (byte)tracks.Length, 1, 0xE0 };
            foreach (var events in tracks)
            {
                var body = new List<byte>();
                int at = 0;
                foreach ((int tick, byte[] bytes) in events.OrderBy(e => e.Tick))
                {
                    var delta = new List<byte> { (byte)((tick - at) & 0x7F) };
                    for (int v = (tick - at) >> 7; v > 0; v >>= 7)
                        delta.Insert(0, (byte)(0x80 | (v & 0x7F)));
                    body.AddRange(delta);
                    body.AddRange(bytes);
                    at = tick;
                }
                body.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
                file.AddRange(new byte[] { (byte)'M', (byte)'T', (byte)'r', (byte)'k', 0, 0, (byte)(body.Count >> 8), (byte)body.Count });
                file.AddRange(body);
            }
            return file.ToArray();
        }

        private static List<(int, byte[])> Notes(int channel, int program, IEnumerable<(int Tick, int Length, int Key)> notes)
        {
            var events = new List<(int, byte[])> { (0, new[] { (byte)(0xC0 | channel), (byte)program }) };
            foreach ((int tick, int length, int key) in notes)
            {
                events.Add((tick, new[] { (byte)(0x90 | channel), (byte)key, (byte)90 }));
                events.Add((tick + length, new[] { (byte)(0x80 | channel), (byte)key, (byte)0 }));
            }
            return events;
        }

        private static MidiSong Song(int beats, params (int Channel, int Program, int PerBeat)[] parts)
            => MidiSong.Parse(Smf(parts.Select(p => Notes(p.Channel, p.Program,
                Enumerable.Range(0, beats * p.PerBeat).Select(i => (i * 480 / p.PerBeat, 480 / p.PerBeat - 10, 48 + i % 24)))).ToArray()));

        [Fact]
        public void ReadsTempoProgramsDrumsAndPedal()
        {
            var melody = Notes(0, 40, new[] { (0, 240, 60), (480, 240, 62) });
            melody.Add((0, new byte[] { 0xFF, 0x51, 3, 0x09, 0x27, 0xC0 }));    // 100 BPM
            melody.Add((0, new byte[] { 0xB0, 64, 127 }));                     // pedal down...
            melody.Add((960, new byte[] { 0xB0, 64, 0 }));                     // ...up at tick 960
            var drums = Notes(9, 0, new[] { (0, 120, 36) });
            MidiSong song = MidiSong.Parse(Smf(melody, drums));

            Assert.Equal(2, song.Parts.Count);
            SongPart violin = song.Parts.Single(p => !p.IsDrums), kit = song.Parts.Single(p => p.IsDrums);
            Assert.Equal((40, 0, 128), (violin.Program, violin.Bank, kit.Bank));
            Assert.Equal(100, song.TempoAt(0));
            Assert.Equal(0.6, violin.Notes[1].Start, 6);        // a quarter at 100 BPM
            Assert.Equal(1.2, violin.Notes[0].Length, 6);       // held by the pedal to tick 960
            Assert.Equal(0.6 * 120 / 480, kit.Notes[0].Length, 6);
            Assert.Equal(new[] { 0.0, 0.6, 1.2, 1.8 }, song.Beats.Take(4).Select(b => Math.Round(b, 6)));
        }

        [Fact]
        public void ASwellFromSilenceDoesNotMakeASilentBlock()
        {
            var notes = Notes(0, 48, new[] { (0, 1900, 60) });
            notes.Add((0, new byte[] { 0xB0, 11, 0 }));
            notes.Add((240, new byte[] { 0xB0, 11, 127 }));
            var tiles = new HashSet<Tile>(Line(0, 0, 40, 0));
            (_, TrackPlan plan) = Lay(MidiSong.Parse(Smf(notes)), tiles);
            Assert.Equal(100, plan.Blocks.Single().Volume);
        }

        [Fact]
        public void RejectsWhatIsNotMidi() => Assert.Throws<InvalidDataException>(() => MidiSong.Parse(new byte[64]));

        /****
        ** Routes
        ****/
        private static Func<Tile, bool> Track(HashSet<Tile> tiles) => tiles.Contains;

        private static IEnumerable<Tile> Line(int x0, int y0, int x1, int y1)
        {
            int n = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            for (int i = 0; i <= n; i++)
                yield return new Tile(x0 + Math.Sign(x1 - x0) * i, y0 + Math.Sign(y1 - y0) * i);
        }

        /// <summary>Rows of a given length, three tiles apart, joined at alternate ends.</summary>
        private static HashSet<Tile> Serpentine(int rows, int width)
        {
            var tiles = new HashSet<Tile>();
            for (int r = 0; r < rows; r++)
            {
                tiles.UnionWith(Line(0, r * 3, width - 1, r * 3));
                if (r + 1 < rows)
                {
                    int x = r % 2 == 0 ? width - 1 : 0;
                    tiles.UnionWith(Line(x, r * 3, x, r * 3 + 3));
                }
            }
            return tiles;
        }

        [Fact]
        public void FollowsATrackRoundItsCorners()
        {
            HashSet<Tile> tiles = Serpentine(3, 10);
            RouteResult route = TrackRoute.Follow(new Tile(-1, 0), Track(tiles));
            Assert.Equal(RouteProblem.None, route.Problem);
            Assert.Equal(tiles.Count, route.Tiles.Count);
            Assert.Equal(new Tile(0, 0), route.Tiles[0]);
        }

        [Fact]
        public void ReportsForksAndMissingTracks()
        {
            var tiles = new HashSet<Tile>(Line(0, 0, 8, 0));
            tiles.UnionWith(Line(4, 1, 4, 3));
            RouteResult fork = TrackRoute.Follow(new Tile(-1, 0), Track(tiles));
            Assert.Equal((RouteProblem.Branch, new Tile(4, 0)), (fork.Problem, fork.At));
            Assert.Equal(RouteProblem.NoTrack, TrackRoute.Follow(new Tile(20, 20), Track(tiles)).Problem);
            // the machine between the middles of two tracks: which one is its own?
            var two = new HashSet<Tile>(Line(0, 0, 8, 0).Concat(Line(0, -2, 8, -2)));
            Assert.Equal(RouteProblem.SeveralStarts, TrackRoute.Follow(new Tile(2, -1), Track(two)).Problem);
        }

        /****
        ** Plans
        ****/
        /// <summary>Walk the route as the game's triggers do (a laid block sounds when she steps on its own track tile,
        /// straight across from it) and check that every block is set off exactly once, at its step, and that every note
        /// then falls on its own time.</summary>
        private static void Walk(MidiSong song, IReadOnlyList<Tile> route, HashSet<Tile> track, TrackPlan plan)
        {
            var blocks = plan.Blocks.ToDictionary(b => b.Tile);    // one block a tile
            var fired = new Dictionary<PlannedBlock, int>();
            var heard = new List<(int Part, int Key, double Time)>();
            for (int i = 0; i < route.Count; i++)
            {
                foreach (PlannedBlock block in blocks.Values.Where(b => b.From == route[i]))
                {
                    Assert.True(fired.TryAdd(block, i), $"block at {block.Tile} set off twice");
                    Assert.Equal(block.Step, i);
                    int out_ = Math.Abs(block.Tile.X - block.From.X) + Math.Abs(block.Tile.Y - block.From.Y);
                    Assert.True(out_ is >= 1 and <= TrackPlanner.MaxDepth && (block.Tile.X == block.From.X || block.Tile.Y == block.From.Y),
                        $"block at {block.Tile} isn't straight across from {block.From}");
                    Assert.True(block.Notes.Count <= 64);
                    foreach (PlannedNote n in block.Notes)
                    {
                        Assert.True(n.Delay >= 0);
                        heard.Add((block.Part.Id, n.Pitch, (i - TrackPlanner.LeadTiles) * plan.SecondsPerTile + n.Delay));
                    }
                }
            }
            Assert.Equal(plan.Blocks.Count, fired.Count);
            Assert.DoesNotContain(plan.Blocks, b => track.Contains(b.Tile));

            double from = song.Beats[song.Bars[song.FirstBar()]];
            var wanted = song.Parts.Except(plan.Dropped)
                .SelectMany(p => p.Notes.Where(n => n.Start - from <= plan.Covered + 1e-6)
                    .Select(n => (p.Id, n.Key, Time: n.Start - from)))
                .OrderBy(n => n.Id).ThenBy(n => n.Key).ThenBy(n => n.Time).ToList();
            var got = heard.OrderBy(n => n.Part).ThenBy(n => n.Key).ThenBy(n => n.Time).ToList();
            Assert.Equal(wanted.Count - plan.LostNotes, got.Count);
            if (plan.LostNotes > 0)
                return;
            for (int i = 0; i < wanted.Count; i++)
            {
                Assert.Equal((wanted[i].Id, wanted[i].Key), (got[i].Part, got[i].Key));
                Assert.True(Math.Abs(wanted[i].Time - got[i].Time) < 1e-6, $"note {wanted[i].Key}: {got[i].Time} instead of {wanted[i].Time}");
            }
        }

        private static (IReadOnlyList<Tile> Route, TrackPlan Plan) Lay(MidiSong song, HashSet<Tile> tiles,
            Func<Tile, bool>? isFree = null, double spt = Spt, Grain grain = Grain.Fine)
        {
            IReadOnlyList<Tile> route = TrackRoute.Follow(new Tile(-1, 0), Track(tiles)).Tiles;
            TrackPlan plan = TrackPlanner.Plan(song, route, Track(tiles), isFree ?? (_ => true), TrackPlanner.Ranked(song.Parts), spt, grain);
            return (route, plan);
        }

        [Fact]
        public void PlaysEveryNoteOnTimeAlongABendingTrack()
        {
            MidiSong song = Song(40, (0, 0, 2), (1, 33, 1), (9, 0, 2));    // 20 s: 100 tiles
            HashSet<Tile> tiles = Serpentine(6, 25);
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles);
            Assert.Empty(plan.Dropped);
            Assert.Equal(0, plan.LostNotes);
            Assert.Equal(plan.Duration, plan.Covered, 6);
            Walk(song, route, tiles, plan);
        }

        /// <summary>A three-note chord on every beat.</summary>
        private static MidiSong Chords(int beats)
            => MidiSong.Parse(Smf(Notes(0, 0, Enumerable.Range(0, beats * 3).Select(i => (i / 3 * 480, 400, 60 + i % 3 * 4)))));

        [Fact]
        public void GivesEveryNoteABlockOfItsOwnWhereThereIsRoom()
        {
            MidiSong song = Chords(32);    // 16 s: 80 tiles
            HashSet<Tile> tiles = Serpentine(6, 25);
            (IReadOnlyList<Tile> route, TrackPlan fine) = Lay(song, tiles);
            Assert.Equal(96, fine.Blocks.Count);
            Assert.All(fine.Blocks, b => Assert.Single(b.Notes));
            Walk(song, route, tiles, fine);

            (_, TrackPlan medium) = Lay(song, tiles, grain: Grain.Medium);
            Assert.Equal(32, medium.Blocks.Count);
            Walk(song, route, tiles, medium);

            (_, TrackPlan coarse) = Lay(song, tiles, grain: Grain.Coarse);
            Assert.Equal(8, coarse.Blocks.Count);    // four beats a bar
            Walk(song, route, tiles, coarse);
        }

        [Fact]
        public void KeepsNotesTogetherWhereThereIsNoRoom()
        {
            MidiSong song = Chords(32);
            var tiles = new HashSet<Tile>(Line(0, 0, 90, 0));
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles, t => t.Y == -1 && t.X % 2 == 0);    // every other tile of one side
            Assert.Empty(plan.Dropped);
            Assert.Equal(0, plan.LostNotes);
            Assert.Contains(plan.Blocks, b => b.Notes.Count > 1);
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void TellsHowMuchTrackASongTakes()
        {
            MidiSong song = Song(40, (0, 0, 2));
            double length = TrackPlanner.Length(song, song.Parts);
            foreach (double spt in new[] { 0.2, 0.4 })
            {
                int tiles = TrackPlanner.TilesFor(length, spt);
                (_, TrackPlan enough) = Lay(song, new HashSet<Tile>(Line(0, 0, tiles - 1, 0)), spt: spt);
                Assert.Equal(tiles, enough.NeededTiles);
                Assert.Equal(enough.Duration, enough.Covered, 6);
                (_, TrackPlan shorter) = Lay(song, new HashSet<Tile>(Line(0, 0, tiles - 2, 0)), spt: spt);
                Assert.True(shorter.Covered < shorter.Duration);
            }
        }

        [Fact]
        public void StandsAChordInAColumnOutFromTheTrack()
        {
            MidiSong song = Chords(32);
            var tiles = new HashSet<Tile>(Line(0, 0, 90, 0));
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles);
            Assert.Equal(96, plan.Blocks.Count);
            foreach (var chord in plan.Blocks.GroupBy(b => b.Step))
            {
                Assert.Equal(3, chord.Count());
                PlannedBlock[] up = chord.OrderBy(b => Math.Abs(b.Tile.Y)).ToArray();
                Assert.Single(up.Select(b => (b.Tile.X, Math.Sign(b.Tile.Y))).Distinct());
                Assert.Equal(new[] { 1, 2, 3 }, up.Select(b => Math.Abs(b.Tile.Y)).ToArray());
                Assert.Equal(new[] { 60, 64, 68 }, up.Select(b => b.Notes.Single().Pitch).ToArray());    // lowest nearest
            }
            Walk(song, route, tiles, plan);
        }

        /// <summary>Rows with a single tile between them: each tile between serves one row, and nothing is lost.</summary>
        [Fact]
        public void LaysRowsOneTileApart()
        {
            MidiSong song = Chords(32);
            var tiles = new HashSet<Tile>();
            for (int r = 0; r < 6; r++)
            {
                tiles.UnionWith(Line(0, r * 2, 24, r * 2));
                if (r + 1 < 6)
                    tiles.Add(new Tile(r % 2 == 0 ? 24 : 0, r * 2 + 1));
            }
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles);
            Assert.Empty(plan.Dropped);
            Assert.Equal(0, plan.LostNotes);
            Assert.Contains(plan.Blocks, b => b.Tile.Y is > 0 and < 10);
            Assert.DoesNotContain(plan.Blocks, b => tiles.Contains(b.Tile));
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void StopsAColumnAtAnotherTrack()
        {
            var tiles = new HashSet<Tile>(Line(0, 0, 90, 0));
            var other = new HashSet<Tile>(Line(0, 2, 90, 2));
            MidiSong song = Chords(32);
            IReadOnlyList<Tile> route = TrackRoute.Follow(new Tile(-1, 0), Track(tiles)).Tiles;
            // nothing free on the far side: only the tiles between the two tracks, which our steps alone set off
            TrackPlan plan = TrackPlanner.Plan(song, route, t => tiles.Contains(t) || other.Contains(t), t => t.Y >= 0, song.Parts, Spt);
            Assert.Equal(0, plan.LostNotes);
            Assert.All(plan.Blocks, b => Assert.Equal(1, b.Tile.Y));    // a column doesn't cross the other track
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void GoesRoundWhatIsInTheWay()
        {
            MidiSong song = Song(32, (0, 0, 2), (9, 0, 1));
            var tiles = new HashSet<Tile>(Line(0, 0, 90, 0));
            var random = new Random(3);
            var rocks = new HashSet<Tile>(Enumerable.Range(0, 80).Select(_ => new Tile(random.Next(90), random.Next(2) * 2 - 1)));
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles, t => !rocks.Contains(t));
            Assert.DoesNotContain(plan.Blocks, b => rocks.Contains(b.Tile));
            Assert.Equal(0, plan.LostNotes);
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void SaysHowMuchAShortTrackHolds()
        {
            MidiSong song = Song(100, (0, 0, 1));    // 50 s: 250 tiles
            var tiles = new HashSet<Tile>(Line(0, 0, 49, 0));
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles);
            Assert.Equal(46 * Spt, plan.Covered, 6);
            Assert.Equal(252, plan.NeededTiles);    // 49.5 s of notes, the run-up and the first tile
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void DropsTheLeastImportantPartsWhenThereIsNoRoom()
        {
            // eight parts, but a tile takes a second and only one side is free: a tile a second for eight parts
            MidiSong song = Song(64, Enumerable.Range(0, 8).Select(c => (c, c * 4, 2)).ToArray());
            var tiles = new HashSet<Tile>(Line(0, 0, 60, 0));
            (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles, t => t.Y < 0, spt: 1);
            Assert.NotEmpty(plan.Dropped);
            Assert.True(plan.Dropped.Count < 8);
            Walk(song, route, tiles, plan);
        }

        [Fact]
        public void LaysTheBundledSongsWhole()
        {
            string[] files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "midi"), "*.mid");
            Assert.NotEmpty(files);
            foreach (string file in files)
            {
                MidiSong song = MidiSong.Load(file);
                HashSet<Tile> tiles = Serpentine(12, 40);
                (IReadOnlyList<Tile> route, TrackPlan plan) = Lay(song, tiles);
                Assert.True(plan.Blocks.Count > 0, file);
                Assert.True(plan.Dropped.Count == 0 && plan.LostNotes == 0 && plan.Covered >= plan.Duration - 1e-6, file);
                Walk(song, route, tiles, plan);
            }
        }
    }
}

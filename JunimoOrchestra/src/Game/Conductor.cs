using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using JunimoOrchestra.Data;
using JunimoOrchestra.Track;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Newtonsoft.Json;
using StardewValley;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace JunimoOrchestra.Game
{
    /// <summary>What a conductor stand remembers, in its modData (so it keeps it when picked up and moved).</summary>
    internal sealed class ConductorSettings
    {
        public const string ModDataKey = "link1412.JunimoOrchestra/conductor";

        /// <summary>Marks the blocks this stand laid.</summary>
        public string Id = "";

        /// <summary>The MIDI file's name.</summary>
        public string Song = "";

        /// <summary>Parts the player switched on or off (the rest are on if among the first few).</summary>
        public Dictionary<int, bool> Parts = new();

        /// <summary>The track as laid, "x,y x,y ...", and the pixels a frame she runs on it; null when nothing is laid.</summary>
        public string? Route;
        public float Pace;

        /// <summary>How much each block holds.</summary>
        public Grain Grain;

        /// <summary>Her speed on this track, percent of the speed it was laid for.</summary>
        public int Speed = 100;

        public static ConductorSettings Read(SObject machine)
        {
            ConductorSettings? settings = null;
            if (machine.modData.TryGetValue(ModDataKey, out string? raw))
            {
                try
                {
                    settings = JsonConvert.DeserializeObject<ConductorSettings>(raw);
                }
                catch (JsonException)
                {
                    // unreadable: start afresh
                }
            }
            settings ??= new ConductorSettings();
            settings.Parts ??= new();
            if (settings.Speed <= 0)
                settings.Speed = 100;
            if (string.IsNullOrEmpty(settings.Id))
                settings.Id = Guid.NewGuid().ToString("N")[..12];
            return settings;
        }

        public void Write(SObject machine) => machine.modData[ModDataKey] = JsonConvert.SerializeObject(this);

        public IEnumerable<Tile> RouteTiles()
        {
            foreach (string pair in (this.Route ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] xy = pair.Split(',');
                if (xy.Length == 2 && int.TryParse(xy[0], out int x) && int.TryParse(xy[1], out int y))
                    yield return new Tile(x, y);
            }
        }
    }

    /// <summary>A laid track she can run: the stand it belongs to, the pixels a frame it was laid for, and her speed on
    /// it (percent).</summary>
    internal sealed record LaidTrack(SObject Machine, float Pace, int Speed);

    /// <summary>A song as the stand would lay it now.</summary>
    internal sealed class ConductorPlan
    {
        public RouteProblem Problem;
        public Tile ProblemAt;
        public IReadOnlyList<Tile> Route = Array.Empty<Tile>();
        public TrackPlan? Plan;
        public double SecondsPerTile = Conductor.SecondsPerTileAtFull;
    }

    /// <summary>
    /// The conductor stand and the Junimo track. The stand lays a MIDI file along the track next to it as ordinary
    /// instrument blocks (<see cref="TrackPlanner"/>), and while she runs on a laid track her speed is the one it was
    /// laid for, whatever coffee, boots or horse she has. Only the speed set for that track changes it (on the stand, or
    /// with the <see cref="MoveSpeed"/> keys while on it), and the stand's blocks then play that much faster or slower,
    /// so the song stays in step.
    /// </summary>
    internal sealed class Conductor
    {
        public const string MachineId = "link1412.JunimoOrchestra_conductor";

        /// <summary>The track's item and its floor (Data/FloorsAndPaths).</summary>
        public const string TrackId = "link1412.JunimoOrchestra_track";

        /// <summary>modData of a block a stand laid: the stand's id.</summary>
        public const string BlockKey = "link1412.JunimoOrchestra/track";

        /// <summary>modData on a laid block: the track tile ("x,y") whose step sets it off. Such a block answers to that
        /// tile alone, from however far straight across, so stretches of track can lie close and share the ground between.</summary>
        public const string FromKey = "link1412.JunimoOrchestra/from";

        /// <summary>The track tile a laid block answers to, if it is one.</summary>
        public static bool SetOffFrom(SObject block, out Point tile)
        {
            tile = default;
            if (!block.modData.TryGetValue(FromKey, out string? text))
                return false;
            int comma = text.IndexOf(',');
            if (comma < 0 || !int.TryParse(text.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                || !int.TryParse(text.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                return false;
            tile = new Point(x, y);
            return true;
        }

        public const string MidiFolder = "midi";

        /// <summary>The game's own Flute Block and Drum Block: what the blocks a stand lays look like (they still sound as
        /// their part's instrument).</summary>
        private static string LookFor(Family family) => family.IsDrumKit ? "(O)463" : "(O)464";

        /// <summary>A tile a sixteenth at 75 BPM: about the game's own running pace, in a whole number of frames.</summary>
        public const double SecondsPerTileAtFull = 0.2;

        /// <summary>The slowest a short track makes her run to fit a song.</summary>
        public const double SecondsPerTileAtHalf = SecondsPerTileAtFull * 2;

        /// <summary>Parts switched on to begin with.</summary>
        public const int DefaultParts = 8;

        /// <summary>How much of a part its listen button plays.</summary>
        private const double AuditionSeconds = 8;

        private const double PreviewSeconds = 20;

        private readonly ModEntry mod;
        private readonly Dictionary<string, (DateTime Written, MidiSong? Song, string? Error)> songs = new();

        // the laid tracks where she is
        private readonly Dictionary<Point, LaidTrack> paces = new();
        private GameLocation? pacedLocation;

        private (GameLocation Location, ConductorPlan Plan, double Until)? preview;

        public Conductor(ModEntry mod)
        {
            this.mod = mod;
        }

        private static double Now => Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;

        public static bool IsMachine(Item? item) => item is SObject obj && obj.bigCraftable.Value && obj.ItemId == MachineId;

        public static bool IsTrack(GameLocation location, Tile tile)
            => location.terrainFeatures.TryGetValue(new Vector2(tile.X, tile.Y), out TerrainFeature? feature)
               && feature is Flooring floor && floor.whichFloor.Value == TrackId;

        /****
        ** Songs
        ****/
        /// <summary>Where MIDI files are looked for: the content packs' midi folders, the mod's own, the bundled ones.</summary>
        public IEnumerable<string> SongFolders()
            => this.mod.Packs.Folders(MidiFolder)
                .Append(Path.Combine(this.mod.Helper.DirectoryPath, MidiFolder))
                .Append(Path.Combine(this.mod.Helper.DirectoryPath, "assets", MidiFolder));

        /// <summary>The MIDI files by name; of two with a name, the first folder's.</summary>
        public List<(string Name, string Path)> Songs()
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in this.SongFolders())
            {
                if (!Directory.Exists(folder))
                    continue;
                foreach (string file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    if (file.EndsWith(".mid", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".midi", StringComparison.OrdinalIgnoreCase))
                        found.TryAdd(Path.GetFileName(file), file);
                }
            }
            return found.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => (p.Key, p.Value)).ToList();
        }

        /// <summary>A song by its file name, parsed once per version of the file.</summary>
        public (MidiSong? Song, string? Error) Song(string name)
        {
            string? path = this.Songs().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Path;
            if (path == null)
                return (null, null);
            DateTime written = File.GetLastWriteTimeUtc(path);
            if (this.songs.TryGetValue(path, out var known) && known.Written == written)
                return (known.Song, known.Error);
            MidiSong? song = null;
            string? error = null;
            try
            {
                song = MidiSong.Load(path);
                if (song.Parts.Count == 0)
                    (song, error) = (null, "no notes");
            }
            catch (Exception ex)
            {
                error = ex.Message;
                this.mod.Monitor.Log($"Can't read {path}: {ex.Message}", StardewModdingAPI.LogLevel.Warn);
            }
            this.songs[path] = (written, song, error);
            return (song, error);
        }

        /// <summary>The parts to lay, most important first.</summary>
        public static List<SongPart> Chosen(MidiSong song, ConductorSettings settings)
            => TrackPlanner.Ranked(song.Parts)
                .Where((p, i) => settings.Parts.TryGetValue(p.Id, out bool on) ? on : i < DefaultParts)
                .ToList();

        /****
        ** Planning and laying
        ****/
        /// <summary>The track next to a stand, and the song laid along it (no plan without a track or a song).</summary>
        public ConductorPlan Plan(GameLocation location, SObject machine, ConductorSettings settings)
        {
            var result = new ConductorPlan();
            var stand = new Tile((int)machine.TileLocation.X, (int)machine.TileLocation.Y);
            RouteResult route = TrackRoute.Follow(stand, t => IsTrack(location, t));
            result.Problem = route.Problem;
            result.ProblemAt = route.At;
            result.Route = route.Tiles;
            (MidiSong? song, _) = this.Song(settings.Song);
            if (route.Problem != RouteProblem.None || song == null)
                return result;

            List<SongPart> parts = Chosen(song, settings);
            double spt = FitPace(song, parts, route.Tiles.Count);
            result.SecondsPerTile = spt;
            result.Plan = TrackPlanner.Plan(song, route.Tiles, t => IsTrack(location, t), t => IsFree(location, t, settings.Id),
                parts, spt, settings.Grain);
            return result;
        }

        /// <summary>The speed at which the song ends where the track does: never faster than running, nor slower than half.</summary>
        private static double FitPace(MidiSong song, List<SongPart> parts, int tiles)
        {
            int room = Math.Max(1, tiles - TrackPlanner.LeadTiles - 1);
            return Math.Clamp(TrackPlanner.Length(song, parts) / room, SecondsPerTileAtFull, SecondsPerTileAtHalf);
        }

        /// <summary>The track a song takes: the least (run at half speed) and what it takes at full speed.</summary>
        public static (int Least, int Most) TilesNeeded(MidiSong song, List<SongPart> parts)
        {
            double length = TrackPlanner.Length(song, parts);
            return (TrackPlanner.TilesFor(length, SecondsPerTileAtHalf), TrackPlanner.TilesFor(length, SecondsPerTileAtFull));
        }

        private static bool IsFree(GameLocation location, Tile tile, string standId)
        {
            var at = new Vector2(tile.X, tile.Y);
            if (location.objects.TryGetValue(at, out SObject? obj))
                return obj.modData.TryGetValue(BlockKey, out string? owner) && owner == standId;    // replaced on laying
            if (location.terrainFeatures.TryGetValue(at, out TerrainFeature? feature) && feature is not Flooring)
                return false;
            // any floor will do under a block; villagers and pets move off
            return location.CanItemBePlacedHere(at, false, CollisionMask.All & ~(CollisionMask.Characters | CollisionMask.Flooring), CollisionMask.None);
        }

        /// <summary>Lay the song: what the stand laid before goes, then a block per planned block.</summary>
        /// <returns>The blocks laid; 0 (and nothing changed) if there's nothing to lay.</returns>
        public int Build(GameLocation location, SObject machine, ConductorSettings settings)
        {
            ConductorPlan plan = this.Plan(location, machine, settings);
            if (plan.Plan is not { Blocks.Count: > 0 } laid)
                return 0;
            this.Clear(location, machine, settings);
            foreach (PlannedBlock planned in laid.Blocks)
            {
                BlockSettings block = ToBlock(planned);
                Family family = Families.ForProgram(block.Bank, block.Program);
                var obj = ItemRegistry.Create<SObject>(family.QualifiedItemId);
                var at = new Vector2(planned.Tile.X, planned.Tile.Y);
                obj.TileLocation = at;
                block.Look = LookFor(family);
                block.Write(obj);
                obj.modData[BlockKey] = settings.Id;
                obj.modData[FromKey] = string.Create(CultureInfo.InvariantCulture, $"{planned.From.X},{planned.From.Y}");
                location.objects[at] = obj;
            }
            settings.Route = string.Join(" ", plan.Route.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.X},{t.Y}")));
            settings.Pace = (float)(Game1.tileSize / (plan.SecondsPerTile * 60));
            settings.Write(machine);
            this.preview = null;
            this.Invalidate();
            return laid.Blocks.Count;
        }

        /// <summary>Take away the blocks the stand laid here (they cost nothing, so none are given back).</summary>
        public int Clear(GameLocation location, SObject machine, ConductorSettings settings)
        {
            this.mod.Construction.Stop();
            List<Vector2> mine = location.objects.Pairs
                .Where(p => p.Value.modData.TryGetValue(BlockKey, out string? owner) && owner == settings.Id)
                .Select(p => p.Key)
                .ToList();
            foreach (Vector2 tile in mine)
            {
                this.mod.Player.StopBlock(location, tile);
                location.objects.Remove(tile);
            }
            settings.Route = null;
            settings.Pace = 0;
            settings.Write(machine);
            this.preview = null;
            this.Invalidate();
            return mine.Count;
        }

        /// <summary>A taste of one part, sounding as its blocks would: its first notes from the start bar on.</summary>
        /// <returns>The settings to preview and how long they last in seconds.</returns>
        public static (BlockSettings Block, double Seconds) Audition(MidiSong song, SongPart part)
        {
            // from the part's own first note, so one that comes in late isn't heard as silence
            double first = part.Notes[0].Start;

            var block = new BlockSettings
            {
                Bank = part.Bank,
                Program = part.Program,
                Tempo = Math.Clamp(song.TempoAt(first), BlockSettings.MinTempo, BlockSettings.MaxTempo),
                Volume = part.PeakVolume(first, first + AuditionSeconds),
                Reverb = part.Reverb,
                Pan = part.Pan
            };
            double secondsPerTick = 60.0 / block.Tempo / BlockSettings.Ppq, end = 0;
            foreach (SongNote n in part.Notes.Where(n => n.Start < first + AuditionSeconds))
            {
                double start = Math.Max(0, n.Start - first), length = Math.Min(n.Length, AuditionSeconds - start);
                block.Notes.Add(new BlockNote(n.Key, (int)Math.Round(start / secondsPerTick),
                    Math.Max(1, (int)Math.Round(length / secondsPerTick)), n.Velocity));
                end = Math.Max(end, start + length);
            }
            return (block, end);
        }

        private static BlockSettings ToBlock(PlannedBlock planned)
        {
            var block = new BlockSettings
            {
                Bank = planned.Part.Bank,
                Program = planned.Part.Program,
                Tempo = Math.Clamp(planned.Tempo, BlockSettings.MinTempo, BlockSettings.MaxTempo),
                Volume = planned.Volume,
                Reverb = planned.Part.Reverb,
                Pan = planned.Part.Pan,
                Reach = 1    // only the step beside it, whatever the save's reach is
            };
            double secondsPerTick = 60.0 / block.Tempo / BlockSettings.Ppq;
            foreach (PlannedNote n in planned.Notes)
                block.Notes.Add(new BlockNote(n.Pitch, (int)Math.Round(n.Delay / secondsPerTick),
                    Math.Max(1, (int)Math.Round(n.Length / secondsPerTick)), n.Velocity));
            block.Normalize();
            return block;
        }

        /****
        ** Running a laid track
        ****/
        /// <summary>Look at the laid tracks again (a stand laid, cleared or moved).</summary>
        public void Invalidate() => this.pacedLocation = null;

        /// <summary>The laid track she's on, if she's on one.</summary>
        public LaidTrack? TrackUnder(Farmer who)
        {
            GameLocation? location = who.currentLocation;
            if (location == null)
                return null;
            if (location != this.pacedLocation)
            {
                this.pacedLocation = location;
                this.paces.Clear();
                foreach (SObject obj in location.objects.Values)
                {
                    if (!IsMachine(obj))
                        continue;
                    ConductorSettings settings = ConductorSettings.Read(obj);
                    if (settings.Pace <= 0)
                        continue;
                    var track = new LaidTrack(obj, settings.Pace, settings.Speed);
                    foreach (Tile tile in settings.RouteTiles())
                        this.paces[new Point(tile.X, tile.Y)] = track;
                }
            }
            Point p = who.TilePoint;
            return this.paces.TryGetValue(p, out LaidTrack? under) && IsTrack(location, new Tile(p.X, p.Y)) ? under : null;
        }

        /// <summary>Set her speed on a stand's track; what's sounding and still to sound changes with it.</summary>
        public void SetSpeed(SObject machine, int percent)
        {
            ConductorSettings settings = ConductorSettings.Read(machine);
            if (settings.Speed == percent)
                return;
            double longer = (double)settings.Speed / percent;
            settings.Speed = percent;
            settings.Write(machine);
            this.Invalidate();
            this.mod.Engine.Stretch(longer, Game1.ticks);
        }

        /// <summary>How much faster than written a stand's block should play, set off from the track; null for any other.
        /// A block holds how long to wait before each of its notes, worked out for the track's speed; those waits, and
        /// the notes, are divided by hers.</summary>
        public double? PaceOf(SObject block)
            => block.modData.ContainsKey(BlockKey) && this.TrackUnder(Game1.player) is { } track ? track.Speed / 100.0 : null;

        /****
        ** Preview
        ****/
        public void ShowPreview(GameLocation location, ConductorPlan plan) => this.preview = (location, plan, Now + PreviewSeconds);

        public void HidePreview() => this.preview = null;

        /// <summary>The blocks to be laid, faint.</summary>
        public void DrawPreview(SpriteBatch b)
        {
            if (this.preview is not { } shown || shown.Location != Game1.currentLocation || shown.Plan.Plan is not { } plan)
                return;
            if (Now > shown.Until)
            {
                this.preview = null;
                return;
            }
            static Vector2 Screen(Tile t) => Game1.GlobalToLocal(Game1.viewport, new Vector2(t.X * 64, t.Y * 64));
            foreach (PlannedBlock block in plan.Blocks)
            {
                var look = ItemRegistry.GetDataOrErrorItem(LookFor(Families.ForProgram(block.Part.Bank, block.Part.Program)));
                b.Draw(look.GetTexture(), Screen(block.Tile), look.GetSourceRect(),
                    Color.White * 0.65f, 0f, Vector2.Zero, 4f, SpriteEffects.None, 1f);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace JunimoOrchestra.Game
{
    /// <summary>
    /// The little show when a conductor stand lays a song: Junimos in hard hats pop up along the track, a few tiles apart,
    /// each hammers up the blocks around it, and all is done within four seconds. Only the drawing waits for them: the blocks are in the
    /// world from the start (so saving or leaving halfway loses nothing), and are just not drawn until their Junimo has
    /// got to them. Seen by whoever pressed the button.
    /// </summary>
    internal sealed class Construction
    {
        // game ticks: the last Junimo turns up Wave after the first, takes Settle to land, hammers for Work at most and
        // hops for Cheer, so the show is over in Wave + Settle + Work + Cheer (under four seconds)
        private const int Wave = 24, Settle = 10, Work = 150, Cheer = 30, Pop = 12;

        /// <summary>The stretch of track a Junimo looks after, both sides (longer only on a track that would take more than
        /// <see cref="MaxWorkers"/> of them).</summary>
        private const int TilesPerWorker = 5, MaxWorkers = 80;

        private static readonly Color[] Coats =
        {
            Color.LimeGreen, Color.Orange, Color.HotPink, Color.Turquoise, Color.Gold, Color.MediumOrchid, Color.Tomato, Color.DeepSkyBlue
        };

        /// <summary>The blocks beside one track tile, on one side of it: built in one go.</summary>
        private sealed class Job
        {
            public Vector2 Feet;      // where the Junimo stands to do it (world pixels)
            public Vector2 Toward;    // which way the blocks are
            public readonly List<Vector2> Blocks = new();
        }

        private sealed record Worker(List<Job> Jobs, Color Coat, int Appear, int Step)
        {
            public int Gone => this.Appear + Settle + this.Step * this.Jobs.Count + Cheer;
        }

        /// <summary>When each block appears, on the show's own clock.</summary>
        private readonly Dictionary<Vector2, int> due = new();
        private readonly List<Worker> workers = new();
        private GameLocation? location;
        private Action? done;
        private int screen, clock, end, knocked;

        private static Texture2D? hat, hammer;
        private int[]? headTops;

        /// <summary>Put on the show for the blocks a stand has just laid.</summary>
        /// <param name="whenDone">Called when the last block is up (or she leaves before it is).</param>
        public void Start(GameLocation location, ConductorSettings settings, Action whenDone)
        {
            this.Stop();
            List<Point> route = settings.RouteTiles().Select(t => new Point(t.X, t.Y)).ToList();
            var index = new Dictionary<Point, int>();
            for (int i = 0; i < route.Count; i++)
                index[route[i]] = i;

            var jobs = new Dictionary<(int At, int Side), Job>();
            foreach (var (tile, obj) in location.objects.Pairs)
            {
                if (!obj.modData.TryGetValue(Conductor.BlockKey, out string? owner) || owner != settings.Id
                    || !Conductor.SetOffFrom(obj, out Point from) || !index.TryGetValue(from, out int at))
                    continue;
                Point next = route[Math.Min(at + 1, route.Count - 1)], last = route[Math.Max(at - 1, 0)];
                var across = new Vector2(tile.X - from.X, tile.Y - from.Y);
                int side = (next.X - last.X) * across.Y - (next.Y - last.Y) * across.X < 0 ? -1 : 1;
                if (!jobs.TryGetValue((at, side), out Job? job))
                {
                    Vector2 toward = Vector2.Normalize(across);
                    jobs[(at, side)] = job = new Job { Feet = new Vector2(from.X * 64 + 32, from.Y * 64 + 54) + toward * 8, Toward = toward };
                }
                job.Blocks.Add(tile);
            }
            if (jobs.Count == 0)
            {
                whenDone();
                return;
            }

            this.location = location;
            this.done = whenDone;
            this.screen = Context.ScreenId;
            this.clock = this.end = this.knocked = 0;

            // one Junimo to each stretch of track that has blocks beside it, turning up in a wave from the stand on
            int tiles = Math.Max(TilesPerWorker, (route.Count + MaxWorkers - 1) / MaxWorkers);
            var stretches = jobs.OrderBy(j => j.Key.At).ThenBy(j => j.Key.Side).GroupBy(j => j.Key.At / tiles, j => j.Value).ToList();
            for (int w = 0; w < stretches.Count; w++)
            {
                List<Job> round = stretches[w].ToList();
                var worker = new Worker(round, Coats[w % Coats.Length], 1 + w * Wave / Math.Max(1, stretches.Count - 1),
                    Math.Clamp(Work / round.Count, 2, 30));
                this.workers.Add(worker);
                for (int k = 0; k < round.Count; k++)
                {
                    Job job = round[k];
                    job.Blocks.Sort((a, b) => Vector2.DistanceSquared(a * 64f, job.Feet).CompareTo(Vector2.DistanceSquared(b * 64f, job.Feet)));
                    for (int i = 0; i < job.Blocks.Count; i++)
                        this.due[job.Blocks[i]] = worker.Appear + Settle + worker.Step * (k + 1) + i * 2;
                }
                this.end = Math.Max(this.end, worker.Gone);
            }
            this.end = Math.Max(this.end, this.due.Values.Max() + Pop);
        }

        /// <summary>Drop the show: every block shows, and nothing more is said (cleared, saving, back to the title).</summary>
        public void Stop()
        {
            this.location = null;
            this.done = null;
            this.due.Clear();
            this.workers.Clear();
        }

        private void Finish()
        {
            Action? say = this.done;
            this.Stop();
            say?.Invoke();
        }

        public void Update()
        {
            if (this.location == null || Context.ScreenId != this.screen)
                return;
            if (Game1.currentLocation != this.location)    // she's gone: it's all up when she's back
            {
                this.Finish();
                return;
            }
            if (Game1.activeClickableMenu != null || Game1.paused)
                return;

            this.clock++;
            bool knock = false;
            foreach (var (tile, at) in this.due)
            {
                if (at != this.clock)
                    continue;
                this.location.temporarySprites.Add(new TemporaryAnimatedSprite(5, tile * 64f, new Color(255, 236, 190), 8, false, 45f,
                    0, -1, (tile.Y * 64 + 70) / 10000f));
                knock |= Utility.isOnScreen(tile * 64f, 64);
            }
            if (knock && this.clock - this.knocked >= 7)
            {
                this.knocked = this.clock;
                Game1.playSound("woodyStep");
            }
            foreach (Worker w in this.workers)
            {
                if (this.clock == w.Appear)
                    this.Puff(w.Jobs[0].Feet, w.Coat);
                if (this.clock == w.Gone)
                    this.Puff(w.Jobs[^1].Feet, w.Coat);
            }
            if (this.clock >= this.end)
                this.Finish();
        }

        private void Puff(Vector2 feet, Color colour)
            => this.location!.temporarySprites.Add(new TemporaryAnimatedSprite(10, feet - new Vector2(32, 56), colour, 8, false, 50f));

        /// <summary>How big to draw a block: 0 while it's still to be built, a pop as it goes up, then 1.</summary>
        public float Grow(GameLocation? location, Vector2 tile)
        {
            if (this.location == null || location != this.location || !this.due.TryGetValue(tile, out int at))
                return 1f;
            int age = this.clock - at;
            return age < 0 ? 0f : age < 8 ? 0.4f + age * 0.1f : age < Pop ? 1.2f - (age - 8) * 0.05f : 1f;
        }

        /// <summary>A block that's played before its Junimo gets to it (she's already running) shows at once.</summary>
        public void Reveal(GameLocation location, Vector2 tile)
        {
            if (location == this.location && this.due.TryGetValue(tile, out int at) && at > this.clock)
                this.due[tile] = this.clock;
        }

        /****
        ** Drawing
        ****/
        /// <summary>The builders, sorted into the world with everything else.</summary>
        public void Draw(SpriteBatch b)
        {
            if (this.location == null || this.location != Game1.currentLocation)
                return;
            Texture2D sheet = Game1.content.Load<Texture2D>("Characters\\Junimo");
            this.headTops ??= HeadTops(sheet);
            foreach (Worker w in this.workers)
                this.Draw(b, sheet, w);
        }

        private void Draw(SpriteBatch b, Texture2D sheet, Worker w)
        {
            int t = this.clock - w.Appear;
            if (t < 0)
                return;
            Vector2 feet;
            int frame, hand = 1;
            bool flip = false;
            float lift = 0, size = 4f;
            float? swing = null;
            if (t < Settle)    // there it is
            {
                feet = w.Jobs[0].Feet;
                size = 4f * (t < 6 ? 0.3f + t * 0.15f : 1.2f - (t - 6) * 0.05f);
                frame = 44 + t / 4 % 4;
            }
            else
            {
                int s = t - Settle, k = s / w.Step;
                if (k < w.Jobs.Count)
                {
                    Job job = w.Jobs[k];
                    Vector2 from = k == 0 ? job.Feet : w.Jobs[k - 1].Feet;
                    int walk = Vector2.Distance(from, job.Feet) < 24 ? 0 : Math.Min(10, w.Step / 2), into = s - k * w.Step;
                    if (into < walk)    // a step along
                    {
                        float u = (into + 1) / (float)walk;
                        feet = Vector2.Lerp(from, job.Feet, u);
                        (frame, flip) = Facing(job.Feet - from);
                        frame += this.clock / 3 % 8;
                        lift = -(float)Math.Sin(u * Math.PI) * 10;
                    }
                    else    // hammer it up
                    {
                        feet = job.Feet;
                        float u = (into - walk + 1) / (float)(w.Step - walk);
                        (frame, flip) = Facing(job.Toward);
                        hand = job.Toward.X < -0.5f ? -1 : 1;
                        swing = u < 0.65f ? MathHelper.Lerp(0.2f, -1.1f, u / 0.65f) : MathHelper.Lerp(-1.1f, 1.3f, (u - 0.65f) / 0.35f);
                    }
                }
                else    // done: a hop for joy, and off
                {
                    int c = s - w.Jobs.Count * w.Step;
                    if (c >= Cheer)
                        return;
                    feet = w.Jobs[^1].Feet;
                    frame = 44 + c / 6 % 4;
                    lift = -Math.Abs((float)Math.Sin(c * Math.PI / 15)) * 28;
                }
            }

            Vector2 ground = Game1.GlobalToLocal(Game1.viewport, feet);
            float layer = (feet.Y + 12) / 10000f;
            b.Draw(Game1.shadowTexture, ground, null, Color.White, 0f, Game1.shadowTexture.Bounds.Center.ToVector2(),
                size * 0.75f, SpriteEffects.None, layer - 2e-6f);
            Vector2 at = ground + new Vector2(0, lift);
            b.Draw(sheet, at, new Rectangle(frame % 8 * 16, frame / 8 * 16, 16, 16), w.Coat, 0f, new Vector2(8, 15), size,
                flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None, layer);
            Texture2D helmet = hat ??= Art(
                "...oooooo...",
                "..oYYHHYYo..",
                ".oYYYHHYYYo.",
                ".oYYYHHYYYo.",
                "oDDDDDDDDDDo",
                ".oooooooooo.");
            // its brim sits a row below the top of the head, which bobs from frame to frame
            b.Draw(helmet, at + new Vector2(0, (this.headTops![frame] - 14) * size), null, Color.White, 0f,
                new Vector2(helmet.Width / 2f, helmet.Height - 1), size, SpriteEffects.None, layer + 1e-6f);
            if (swing is float angle)
            {
                Texture2D tool = hammer ??= Art(
                    "ooooooo",
                    "oSSGGGo",
                    "oGGGGGo",
                    "ooooooo",
                    "..oWo..",
                    "..oWo..",
                    "..oWo..",
                    "..ooo..");
                b.Draw(tool, at + new Vector2(hand * 26, -16), null, Color.White, hand * angle, new Vector2(3.5f, 7f), 4f,
                    SpriteEffects.None, layer + 2e-6f);
            }
        }

        /// <summary>The first walking frame (and mirroring) of a Junimo headed a way.</summary>
        private static (int Frame, bool Flip) Facing(Vector2 way)
            => Math.Abs(way.X) > Math.Abs(way.Y) ? (16, way.X < 0) : (way.Y < 0 ? 32 : 0, false);

        /// <summary>The row the head starts on in each of the sheet's first 48 frames (above it there's only the stalk).</summary>
        private static int[] HeadTops(Texture2D sheet)
        {
            var pixels = new Color[sheet.Width * sheet.Height];
            sheet.GetData(pixels);
            var tops = new int[48];
            for (int f = 0; f < tops.Length; f++)
            {
                for (int y = 0; y < 16; y++)
                {
                    int filled = 0;
                    for (int x = 0; x < 16; x++)
                        filled += pixels[(f / 8 * 16 + y) * sheet.Width + f % 8 * 16 + x].A > 0 ? 1 : 0;
                    if (filled >= 6)
                    {
                        tops[f] = y;
                        break;
                    }
                }
            }
            return tops;
        }

        private static Texture2D Art(params string[] rows)
        {
            var pixels = rows.SelectMany(row => row.Select(c => c switch
            {
                'o' => new Color(78, 42, 22),
                'Y' => new Color(255, 200, 36),
                'H' => new Color(255, 238, 150),
                'D' => new Color(222, 138, 18),
                'G' => new Color(150, 156, 168),
                'S' => new Color(214, 220, 230),
                'W' => new Color(176, 110, 54),
                _ => Color.Transparent
            })).ToArray();
            var texture = new Texture2D(Game1.graphics.GraphicsDevice, rows[0].Length, rows.Length);
            texture.SetData(pixels);
            return texture;
        }
    }
}

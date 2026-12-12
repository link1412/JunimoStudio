using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JunimoOrchestra.Data;
using JunimoOrchestra.Game;
using JunimoOrchestra.Track;
using JunimoOrchestra.UI.Pix;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Menus;
using SObject = StardewValley.Object;

namespace JunimoOrchestra.UI
{
    /// <summary>The conductor stand's panel: pick a MIDI file and its parts, see what the track beside the stand holds,
    /// then preview, lay or clear the blocks. Drawn like the tuner, in art pixels at 4x.</summary>
    internal sealed class ConductorMenu : IClickableMenu
    {
        private const int PW = 232, PH = 164, Z = PixCanvas.Z;
        private const int Rows = 5, RowH = 12, ListY = 24;

        private static (SpriteFont? Font, HashSet<char> Chars) glyphs = (null, new HashSet<char>());

        private readonly ModEntry mod;
        private readonly GameLocation location;
        private readonly SObject machine;
        private readonly ConductorSettings settings;

        private readonly List<string> songs;
        private ConductorPlan plan = new();
        private MidiSong? song;
        private string? songError;
        private int songScroll, partScroll;

        // the part being listened to, and until when
        private int auditionPart = -1;
        private double auditionUntil;

        private readonly PixCanvas cv = new();
        private readonly List<(Rectangle Area, Action? Click, Action<int>? Scroll)> hits = new();
        private float mouseX, mouseY;
        private float screenScale = 1f;
        private string? toast;
        private double toastUntil;

        public ConductorMenu(ModEntry mod, GameLocation location, SObject machine)
        {
            this.mod = mod;
            this.location = location;
            this.machine = machine;
            this.settings = ConductorSettings.Read(machine);
            this.songs = mod.Conductor.Songs().Select(s => s.Name).ToList();
            if (!this.songs.Contains(this.settings.Song, StringComparer.OrdinalIgnoreCase))
                this.settings.Song = this.songs.FirstOrDefault() ?? "";
            this.songScroll = Math.Clamp(this.songs.FindIndex(s => s.Equals(this.settings.Song, StringComparison.OrdinalIgnoreCase)) - Rows / 2,
                0, Math.Max(0, this.songs.Count - Rows));
            mod.Conductor.HidePreview();
            this.Replan();
            this.Relayout();
            Game1.playSound("bigSelect");
        }

        private string T(string key) => this.mod.Names.T(key);
        private string T(string key, object tokens) => this.mod.Names.T(key, tokens);
        private static Color Ink => Px.C("ink");
        private static Color Ink2 => Px.C("ink2");
        private static Color White => Px.C("white");
        private static double Now => Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;

        private void Replan()
        {
            (this.song, this.songError) = this.mod.Conductor.Song(this.settings.Song);
            this.plan = this.mod.Conductor.Plan(this.location, this.machine, this.settings);
        }

        private bool Auditioning(int part) => this.auditionPart == part && Now < this.auditionUntil;

        private void StopAudition()
        {
            if (this.auditionPart < 0)
                return;
            this.mod.Player.StopPreview();
            this.auditionPart = -1;
        }

        /// <summary>Play a taste of a part, or stop it if it's the one playing.</summary>
        private void Listen(SongPart part)
        {
            bool playing = this.Auditioning(part.Id);
            this.StopAudition();
            if (playing || this.song == null)
                return;
            (BlockSettings block, double seconds) = Conductor.Audition(this.song, part);
            if (this.mod.Player.Preview(block) == null)
            {
                this.Toast(this.T("hud.loading"));
                return;
            }
            this.auditionPart = part.Id;
            this.auditionUntil = Now + seconds + Audio.SynthEngine.LatencyMs / 1000.0;
        }

        private void Changed()
        {
            this.settings.Write(this.machine);
            this.Replan();
            Game1.playSound("smallSelect");
        }

        private void Toast(string text)
        {
            this.toast = text;
            this.toastUntil = Now + 2.0;
        }

        /****
        ** Actions
        ****/
        private void PickSong(string name)
        {
            if (name == this.settings.Song)
                return;
            this.StopAudition();
            this.settings.Song = name;
            this.settings.Parts.Clear();
            this.partScroll = 0;
            this.Changed();
        }

        /// <summary>Why nothing can be laid, or null.</summary>
        private string? Blocker()
        {
            if (this.songs.Count == 0)
                return this.T("conductor.problem.no-songs");
            if (this.song == null)
                return this.T("conductor.problem.bad-song", new { detail = this.songError ?? "" });
            switch (this.plan.Problem)
            {
                case RouteProblem.NoTrack: return this.T("conductor.problem.no-track");
                case RouteProblem.SeveralStarts: return this.T("conductor.problem.several-starts");
                case RouteProblem.Branch: return this.T("conductor.problem.branch", new { x = this.plan.ProblemAt.X, y = this.plan.ProblemAt.Y });
            }
            if (this.plan.Plan is not { } laid)
                return this.T("conductor.problem.nothing");
            if (Conductor.Chosen(this.song, this.settings).Count == 0)
                return this.T("conductor.problem.no-parts");
            return laid.Blocks.Count == 0 ? this.T("conductor.problem.nothing") : null;
        }

        private void Preview()
        {
            if (this.Blocker() is string why)
            {
                this.Toast(why);
                Game1.playSound("cancel");
                return;
            }
            this.exitThisMenu();
            this.mod.Conductor.ShowPreview(this.location, this.plan);
        }

        private void Build()
        {
            if (this.Blocker() is string why)
            {
                this.Toast(why);
                Game1.playSound("cancel");
                return;
            }
            int count = this.mod.Conductor.Build(this.location, this.machine, this.settings);
            this.exitThisMenu();
            Game1.playSound("junimoMeep1");
            string built = this.T("conductor.built", new { count });
            this.mod.Construction.Start(this.location, this.settings, () =>
            {
                Game1.playSound("junimoMeep1");
                Game1.addHUDMessage(new HUDMessage(built, HUDMessage.newQuest_type));
            });
        }

        private void Clear()
        {
            int count = this.mod.Conductor.Clear(this.location, this.machine, this.settings);
            this.Replan();
            this.Toast(this.T("conductor.cleared", new { count }));
            Game1.playSound(count > 0 ? "trashcan" : "cancel");
        }

        /****
        ** Input
        ****/
        private void Relayout()
        {
            int vw = Game1.uiViewport.Width, vh = Game1.uiViewport.Height;
            this.screenScale = Math.Min(1f, Math.Min((vw - 16) / (float)(PW * Z), (vh - 16) / (float)((PH + 10) * Z)));
            this.cv.OriginX = (int)((vw / this.screenScale - PW * Z) / 2);
            this.cv.OriginY = (int)((vh / this.screenScale - PH * Z) / 2) + 16;
            this.xPositionOnScreen = (int)(this.cv.OriginX * this.screenScale);
            this.yPositionOnScreen = (int)((this.cv.OriginY - 8 * Z) * this.screenScale);
            this.width = (int)(PW * Z * this.screenScale);
            this.height = (int)((PH + 8) * Z * this.screenScale);
        }

        private Point ToArt(int sx, int sy)
            => new((int)Math.Floor((sx / this.screenScale - this.cv.OriginX) / Z), (int)Math.Floor((sy / this.screenScale - this.cv.OriginY) / Z));

        /// <summary>Screen position of an art pixel (debug bridge).</summary>
        internal Point ScreenOf(int ax, int ay)
            => new((int)((this.cv.OriginX + ax * Z) * this.screenScale), (int)((this.cv.OriginY + ay * Z) * this.screenScale));

        private bool Region(int x, int y, int w, int h, Action? click = null, Action<int>? scroll = null)
        {
            var area = new Rectangle(x, y, w, h);
            this.hits.Add((area, click, scroll));
            return area.Contains((int)Math.Floor(this.mouseX), (int)Math.Floor(this.mouseY));
        }

        public override void receiveLeftClick(int x, int y, bool playSound = true)
        {
            Point p = this.ToArt(x, y);
            for (int i = this.hits.Count - 1; i >= 0; i--)
            {
                if (this.hits[i].Click != null && this.hits[i].Area.Contains(p))
                {
                    this.hits[i].Click!();
                    return;
                }
            }
        }

        public override void receiveScrollWheelAction(int direction)
        {
            Point p = this.ToArt(Game1.getMouseX(), Game1.getMouseY());
            for (int i = this.hits.Count - 1; i >= 0; i--)
            {
                if (this.hits[i].Scroll != null && this.hits[i].Area.Contains(p))
                {
                    this.hits[i].Scroll!(direction > 0 ? -1 : 1);
                    return;
                }
            }
        }

        public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds) => this.Relayout();

        protected override void cleanupBeforeExit()
        {
            this.StopAudition();
            this.settings.Write(this.machine);
            base.cleanupBeforeExit();
        }

        /****
        ** Drawing
        ****/
        public override void draw(SpriteBatch b)
        {
            this.Relayout();
            this.hits.Clear();
            this.mouseX = (Game1.getMouseX() / this.screenScale - this.cv.OriginX) / Z;
            this.mouseY = (Game1.getMouseY() / this.screenScale - this.cv.OriginY) / Z;

            b.Draw(Game1.staminaRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), new Color(20, 8, 24) * 0.45f);
            bool scaled = this.screenScale < 0.999f;
            if (scaled)
            {
                b.End();
                b.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null, null, Matrix.CreateScale(this.screenScale));
            }
            this.cv.B = b;

            this.cv.Spr("conductor:card", () => Px.Card(PW, PH, 6, "milk", "rose2", true), 0, 0);
            Texture2D atlas = this.mod.UiAtlas;
            this.cv.Spr(atlas, PixData.AtlasRibbon, (PW - 104) / 2, -8);
            this.cv.Text(this.T("conductor.title"), (PW - 104) / 2, -8, White, PixCanvas.Big, (0, 3, Px.C("berry")), Align.Center, 104, dy: 4);
            bool closeHover = this.Region(PW - 16, -5, 13, 13, () => this.exitThisMenu());
            this.cv.Spr($"round:13:{closeHover}", () => Px.RoundButton(13, "pink", closeHover ? "hover" : "normal"), PW - 16, -5);
            this.cv.Icon("x", White, PW - 13, -1);

            this.DrawSongs();
            this.DrawParts();
            this.DrawGrain();
            this.DrawSpeed();
            this.DrawHideTrack();
            this.DrawInfo();
            this.DrawButtons();

            if (this.toast != null && Now < this.toastUntil)
            {
                int w = Math.Min(PW - 8, PixCanvas.Measure(this.toast) / Z + 12);
                this.cv.Spr($"bubble:{w}:14", () => Px.Bubble(w, 14), (PW - w) / 2, 126);    // over the info box
                this.cv.Text(PixCanvas.Fit(this.toast, (w - 8) * Z), (PW - w) / 2, 126, Ink, align: Align.Center, w: w, dy: 12);
            }

            if (scaled)
            {
                b.End();
                b.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp);
            }
            this.drawMouse(b);
        }

        private void Arrow(int x, int y, string icon, Action click)
        {
            bool hover = this.Region(x, y, 11, 11, click);
            this.cv.Spr($"round:11:{hover}", () => Px.RoundButton(11, "milk", hover ? "hover" : "normal"), x, y);
            (int w, int h) = Px.IconSize(icon);
            this.cv.Icon(icon, Ink, x + (11 - w) / 2, y + (10 - h) / 2);
        }

        private void DrawSongs()
        {
            const int x = 7, w = 84;
            this.cv.Text(this.T("conductor.songs"), x + 2, 12, Ink2, dy: 4);
            int max = Math.Max(0, this.songs.Count - Rows);
            void Scroll(int by) => this.songScroll = Math.Clamp(this.songScroll + by, 0, max);
            if (max > 0)
            {
                this.Arrow(x + w - 23, 11, "up", () => Scroll(-1));
                this.Arrow(x + w - 11, 11, "down", () => Scroll(1));
            }
            this.Region(x, ListY, w, Rows * RowH, scroll: Scroll);
            for (int i = 0; i < Rows && this.songScroll + i < this.songs.Count; i++)
            {
                string name = this.songs[this.songScroll + i];
                bool selected = name.Equals(this.settings.Song, StringComparison.OrdinalIgnoreCase);
                int y = ListY + i * RowH;
                bool hover = this.Region(x, y, w, RowH - 1, () => this.PickSong(name), Scroll);
                string state = selected ? "selected" : hover ? "hover" : "normal";
                this.cv.Spr($"pill:{w}:11:{state}:song", () => Px.Pill(w, 11, state, Ramp.Of("#ff82ad")), x, y);
                this.cv.Text(PixCanvas.Fit(Drawable(Path.GetFileNameWithoutExtension(name)), (w - 8) * Z), x + 4, y, Ink, dy: 6);
            }
            if (this.songs.Count < Rows)
            {
                string hint = this.T("conductor.add-songs");
                this.cv.Text(PixCanvas.Fit(hint, w * Z), x + 2, ListY + (Rows - 1) * RowH, Px.C("ink3"), dy: 6);
            }
        }

        private void DrawParts()
        {
            const int x = 96, w = 129, pill = w - 13;    // the last 13 are the listen button
            this.cv.Text(this.T("conductor.parts"), x + 2, 12, Ink2, dy: 4);
            if (this.song == null)
                return;
            List<SongPart> parts = TrackPlanner.Ranked(this.song.Parts);
            var chosen = Conductor.Chosen(this.song, this.settings).Select(p => p.Id).ToHashSet();
            var dropped = this.plan.Plan?.Dropped.Select(p => p.Id).ToHashSet() ?? new HashSet<int>();
            int max = Math.Max(0, parts.Count - Rows);
            void Scroll(int by) => this.partScroll = Math.Clamp(this.partScroll + by, 0, max);
            if (max > 0)
            {
                this.Arrow(x + w - 23, 11, "up", () => Scroll(-1));
                this.Arrow(x + w - 11, 11, "down", () => Scroll(1));
            }
            this.Region(x, ListY, w, Rows * RowH, scroll: Scroll);
            // a name every part shares (usually the song's title) tells none of them apart
            bool named = parts.Count == 1 || parts.Select(p => p.Name).Distinct().Count() > 1;
            for (int i = 0; i < Rows && this.partScroll + i < parts.Count; i++)
            {
                SongPart part = parts[this.partScroll + i];
                bool on = chosen.Contains(part.Id);
                int y = ListY + i * RowH;
                bool hover = this.Region(x, y, pill, RowH - 1, () =>
                {
                    this.settings.Parts[part.Id] = !on;
                    this.Changed();
                }, Scroll);
                Family family = Families.ForProgram(part.Bank, part.Program);
                string state = on ? "selected" : hover ? "hover" : "normal";
                this.cv.Spr($"pill:{pill}:11:{state}:{family.Key}", () => Px.Pill(pill, 11, state, Ramp.Of(family.Accent)), x, y);
                if (on)
                    this.cv.Icon("check", dropped.Contains(part.Id) ? Px.C("ink3") : Ink, x + 4, y + 2);
                string count = part.Notes.Count.ToString();
                int room = (pill - 22) * Z - PixCanvas.Measure(count);    // screen px between the check and the count
                this.DrawPartName(named ? Drawable(part.Name) : "", this.mod.Names.Sounding(part.Bank, part.Program), x + 14, y, room, on);
                this.cv.Text(count, x, y, on ? Ink : Ink2, align: Align.Right, w: pill - 4, dy: 6);

                bool playing = this.Auditioning(part.Id);
                bool listenHover = this.Region(x + w - 11, y, 11, 11, () => this.Listen(part), Scroll);
                string look = listenHover || playing ? "hover" : "normal";
                this.cv.Spr($"round:11:{listenHover || playing}", () => Px.RoundButton(11, "milk", look), x + w - 11, y);
                string icon = playing ? "stop" : "play";
                (int iw, int ih) = Px.IconSize(icon);
                this.cv.Icon(icon, Ink, x + w - 11 + (11 - iw) / 2, y + (10 - ih) / 2);
            }
        }

        /// <summary>A part's track name, then the instrument it sounds as. The instrument is never cut for the name.</summary>
        private void DrawPartName(string track, string instrument, int x, int y, int room, bool on)
        {
            Color first = on ? Ink : Ink2;
            if (track.Length > 0 && !track.Equals(instrument, StringComparison.OrdinalIgnoreCase))
            {
                int gap = 3 * Z;
                string shown = PixCanvas.Fit(track, room - gap - PixCanvas.Measure(instrument));
                if (shown.Length > 2)
                {
                    int used = this.cv.Text(shown, x, y, first, dy: 6) + gap;
                    this.cv.Text(PixCanvas.Fit(instrument, room - used), x, y, on ? Ink : Px.C("ink3"), dx: used, dy: 6);
                    return;
                }
            }
            this.cv.Text(PixCanvas.Fit(instrument, room), x, y, first, dy: 6);
        }

        /// <summary>Only what the game's font can draw: names come from files, and a missing glyph would throw.</summary>
        private static string Drawable(string text)
        {
            if (glyphs.Font != PixCanvas.Small)    // a language change brings another font
                glyphs = (PixCanvas.Small, new HashSet<char>(PixCanvas.Small.Characters));
            return new string(text.Where(glyphs.Chars.Contains).ToArray()).Trim();
        }

        /// <summary>Whether to draw the track at all: it goes on working, so a farm can look as it did.</summary>
        private void DrawHideTrack()
        {
            const int x = 164, y = 100, w = 61;
            bool hidden = this.mod.Config.HideTrack;
            bool hover = this.Region(x, y, w, 11, () =>
            {
                this.mod.Config.HideTrack = !hidden;
                this.mod.SaveConfig();
                if (!hidden)
                    this.Toast(this.T("conductor.track.hidden"));
                Game1.playSound("drumkit6");
            });
            string state = hidden ? "selected" : hover ? "hover" : "normal";
            this.cv.Spr($"pill:{w}:11:{state}:hide", () => Px.Pill(w, 11, state, Ramp.Of("#9ccf6a")), x, y);
            if (hidden)
                this.cv.Icon("check", Ink, x + 4, y + 2);
            this.cv.Text(PixCanvas.Fit(this.T("conductor.track.hide"), (w - 16) * Z), x + 14, y, Ink, dy: 6);
        }

        /// <summary>How much a block holds: a note where there's room, a beat, or a bar.</summary>
        private void DrawGrain()
        {
            const int x = 33, y = 87, w = 28;
            this.cv.Text(this.T("conductor.grain"), 9, y, Ink2, dy: 6);
            foreach (Grain grain in Enum.GetValues<Grain>())
            {
                string name = grain.ToString().ToLowerInvariant();
                bool chosen = this.settings.Grain == grain;
                int bx = x + (int)grain * (w + 2);
                bool hover = this.Region(bx, y, w, 11, () =>
                {
                    if (this.settings.Grain == grain)
                        return;
                    this.settings.Grain = grain;
                    this.Changed();
                    if (this.settings.Route != null)    // the blocks on the ground are as they were
                        this.Toast(this.T("conductor.grain.rebuild"));
                });
                string state = chosen ? "selected" : hover ? "hover" : "normal";
                this.cv.Spr($"pill:{w}:11:{state}:grain", () => Px.Pill(w, 11, state, Ramp.Of("#ff82ad")), bx, y);
                this.cv.Text(this.T($"conductor.grain.{name}"), bx, y, Ink, align: Align.Center, w: w, dy: 6);
            }
            string about = this.T($"conductor.grain.{this.settings.Grain.ToString().ToLowerInvariant()}.about");
            this.cv.Text(PixCanvas.Fit(about, 97 * Z), 128, y, Px.C("ink3"), dy: 6);
        }

        /// <summary>Her speed on this stand's track against the one it was laid for, with buttons to change and reset it.
        /// The speed keys change the same while she runs.</summary>
        private void DrawSpeed()
        {
            const int y = 100;
            int speed = this.settings.Speed;
            this.cv.Text(this.T("conductor.speed"), 9, y, Ink2, dy: 6);
            this.StepButton(33, y, "minus", () => this.SetSpeed(MoveSpeed.Step(speed, up: false)));
            this.cv.Text(MoveSpeed.Compare(this.mod.Names, speed), 45, y, speed == 100 ? Px.C("mintD") : Px.C("cur2"),
                align: Align.Center, w: 58, dy: 6);
            this.StepButton(104, y, "plus", () => this.SetSpeed(MoveSpeed.Step(speed, up: true)));

            KeybindList slower = this.mod.Config.SpeedSlower, faster = this.mod.Config.SpeedFaster;
            if (speed != 100)
            {
                const int bx = 119, bw = 43;
                bool hover = this.Region(bx, y, bw, 11, () => this.SetSpeed(100));
                string state = hover ? "hover" : "normal";
                this.cv.Spr($"pill:{bw}:11:{state}:reset", () => Px.Pill(bw, 11, state, Ramp.Of("#ffc04d")), bx, y);
                this.cv.Text(this.T("conductor.speed.reset"), bx, y, Ink, align: Align.Center, w: bw, dy: 6);
            }
            else if (slower.IsBound && faster.IsBound)    // once changed, the reset button is here
            {
                string hint = this.T("conductor.speed.hint", new { slower = MoveSpeed.KeyName(slower), faster = MoveSpeed.KeyName(faster) });
                this.cv.Text(PixCanvas.Fit(hint, 45 * Z), 119, y, Px.C("ink3"), dy: 6);
            }
        }

        private void SetSpeed(int percent)
        {
            this.settings.Speed = percent;
            this.mod.Conductor.SetSpeed(this.machine, percent);
            Game1.playSound("drumkit6");
        }

        private void StepButton(int x, int y, string icon, Action click)
        {
            bool hover = this.Region(x, y, 11, 11, click);
            this.cv.Spr($"round:11:{hover}", () => Px.RoundButton(11, "milk", hover ? "hover" : "normal"), x, y);
            (int w, int h) = Px.IconSize(icon);
            this.cv.Icon(icon, Ink, x + (11 - w) / 2, y + (10 - h) / 2);
        }

        /// <summary>How much track the chosen parts take, or whether what's laid is enough; said before there is any track,
        /// which is when it's needed.</summary>
        private string TrackNeeded()
        {
            if (this.song == null || Conductor.Chosen(this.song, this.settings) is not { Count: > 0 } chosen)
                return "";
            (int least, int most) = Conductor.TilesNeeded(this.song, chosen);
            if (this.plan.Plan is not { } laid)
                return this.T("conductor.info.need", new { min = least, max = most });
            return laid.RouteTiles < least
                ? this.T("conductor.info.more", new { tiles = laid.RouteTiles, more = least - laid.RouteTiles })
                : this.T("conductor.info.enough", new { tiles = laid.RouteTiles, blocks = laid.Blocks.Count });
        }

        /// <summary>How many of the blocks are one note, and what would get more.</summary>
        private string Singles(TrackPlan laid)
        {
            int single = laid.Blocks.Count(b => b.Notes.Count == 1);
            if (single == laid.Blocks.Count)
                return this.T("conductor.info.single.all");
            return this.T("conductor.info.single.most", new { percent = 100 * single / laid.Blocks.Count });
        }

        private void DrawInfo()
        {
            const int x = 7, y = 114, w = 218;
            this.cv.Spr("conductor:info", () => Px.Box(w, 26, 3, Px.C("milk4"), Px.C("white")), x, y);
            string first, second;
            Color colour = Ink;
            string? blocker = this.Blocker();
            TrackPlan? laid = this.plan.Plan;
            first = this.TrackNeeded();
            if (blocker != null)
            {
                second = blocker;
                colour = Px.C("cur2");
            }
            else if (laid!.Covered < laid.Duration - 0.05)
            {
                second = this.T("conductor.info.short", new { seconds = Math.Max(1, (int)laid.Covered), total = (int)Math.Ceiling(laid.Duration) });
                colour = Px.C("goldD");
            }
            else if (laid.Dropped.Count > 0 || laid.LostNotes > 0)
            {
                second = laid.Dropped.Count > 0
                    ? this.T("conductor.info.dropped", new { count = laid.Dropped.Count })
                    : this.T("conductor.info.lost", new { count = laid.LostNotes });
                colour = Px.C("goldD");
            }
            else
            {
                second = this.settings.Grain == Grain.Fine
                    ? this.Singles(laid)
                    : this.T("conductor.info.ready", new { seconds = (int)Math.Ceiling(laid.Duration) });
                colour = Px.C("mintD");
            }
            if (first.Length == 0)
                this.cv.Text(PixCanvas.Fit(second, (w - 8) * Z), x, y + 7, colour, align: Align.Center, w: w, dy: 2);
            else
            {
                this.cv.Text(PixCanvas.Fit(first, (w - 8) * Z), x, y + 2, Ink, align: Align.Center, w: w, dy: 4);
                this.cv.Text(PixCanvas.Fit(second, (w - 8) * Z), x, y + 13, colour, align: Align.Center, w: w, dy: 4);
            }
        }

        private void DrawButtons()
        {
            const int y = 143, w = 68, h = 17;
            void Button(int x, string key, string style, Action click, Color text)
            {
                bool hover = this.Region(x, y, w, h, click);
                this.cv.Spr($"btn:{w}:{h}:{style}:{hover}", () => Px.Button(w, h, style, hover ? "hover" : "normal"), x, y);
                this.cv.Text(this.T(key), x, y, text, align: Align.Center, w: w, dy: 14);
            }
            Button(7, "conductor.preview", "milk", this.Preview, Ink);
            Button(82, "conductor.build", "pink", this.Build, White);
            Button(157, "conductor.clear", "gold", this.Clear, Ink);
        }
    }
}

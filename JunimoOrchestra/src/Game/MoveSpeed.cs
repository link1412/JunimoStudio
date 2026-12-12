using System;
using JunimoOrchestra.UI;
using JunimoOrchestra.UI.Pix;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Utilities;
using StardewValley;

namespace JunimoOrchestra.Game
{
    /// <summary>
    /// The player's own movement speed, for walking a row of blocks at the tempo it was laid out for: one tile is one
    /// step of the music, so the speed is the tempo. The slower and faster keys go through 25–200%, with Shift by 5%;
    /// the reset key goes back to 100%. Scales <see cref="Farmer.getMovementSpeed"/> for the local player only (see
    /// <see cref="Patches"/>), outside cutscenes. After a change a tag over her head shows the speed and what a tile
    /// takes at it. Back to 100% on returning to the title.
    ///
    /// On a laid Junimo track 100% is the speed the track was laid for, so the tag only says how much faster or slower
    /// she is and which key puts it back, and comes up again when she steps onto a track with it still changed.
    /// </summary>
    internal sealed class MoveSpeed
    {
        private static readonly int[] Steps = { 25, 50, 75, 100, 125, 150, 200 };
        private const int Min = 10, Max = 300, Fine = 5;
        private const int Scale = 3;
        private const double ShowSeconds = 2.0, FadeSeconds = 0.4;

        private readonly Func<ModConfig> config;
        private readonly SoundNames names;
        private readonly IInputHelper input;
        private readonly Func<int?> trackSpeed;
        private readonly Action<int> setTrackSpeed;
        private double shownAt = double.NegativeInfinity;
        private bool wasOnTrack;
        private double leftTrackAt = double.NegativeInfinity;

        /// <summary>Off a track this long, stepping back on is a new run (not a corner cut).</summary>
        private const double NewRunAfter = 3.0;

        /// <param name="trackSpeed">The speed of the laid Junimo track she is on, or null off one.</param>
        /// <param name="setTrackSpeed">Change that track's speed.</param>
        public MoveSpeed(Func<ModConfig> config, SoundNames names, IInputHelper input, Func<int?> trackSpeed, Action<int> setTrackSpeed)
        {
            this.config = config;
            this.names = names;
            this.input = input;
            this.trackSpeed = trackSpeed;
            this.setTrackSpeed = setTrackSpeed;
        }

        /// <summary>The speed the keys change now: the track's while she's on one, else her own.</summary>
        public int Current => Context.IsWorldReady && this.trackSpeed() is int track ? track : Percent;

        /// <summary>The next of the speed steps up or down (the same if there is none).</summary>
        public static int Step(int from, bool up, bool fine = false)
        {
            if (fine)
                return Math.Clamp(from + (up ? Fine : -Fine), Min, Max);
            int next = up ? Array.Find(Steps, s => s > from) : Array.FindLast(Steps, s => s < from);
            return next > 0 ? next : from;
        }

        /// <summary>Remind her of a changed speed as she comes onto a track; it stays hers to change or not.</summary>
        public void Update()
        {
            int? speed = Context.IsWorldReady ? this.trackSpeed() : null;
            bool on = speed != null;
            if (on && !this.wasOnTrack && speed != 100 && Now - this.leftTrackAt > NewRunAfter)
                this.shownAt = Now;
            if (!on && this.wasOnTrack)
                this.leftTrackAt = Now;
            this.wasOnTrack = on;
        }

        /// <summary>A track's speed against the one it was laid for, in words.</summary>
        public static string Compare(SoundNames names, int percent)
            => percent == 100 ? names.T("conductor.speed.right")
                : percent > 100 ? names.T("conductor.speed.faster", new { percent = percent - 100 })
                : names.T("conductor.speed.slower", new { percent = 100 - percent });

        /// <summary>A keybind as it reads on a keyboard.</summary>
        public static string KeyName(KeybindList keys)
            => keys.ToString().Replace("OemOpenBrackets", "[").Replace("OemCloseBrackets", "]").Replace("OemPipe", "\\");

        /// <summary>Her own speed off the tracks, in percent (read by the Harmony postfix).</summary>
        public static int Percent { get; private set; } = 100;

        private static double Now => Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;

        /// <summary>Her own speed back to normal (on returning to the title). The tracks keep theirs.</summary>
        public void Reset() => Percent = 100;

        /// <summary>Set the speed directly (the debug bridge), with the tag.</summary>
        public void Set(int percent)
        {
            this.Change(Math.Clamp(percent, Min, Max));
            this.shownAt = Now;
        }

        private void Change(int percent)
        {
            if (Context.IsWorldReady && this.trackSpeed() != null)
                this.setTrackSpeed(percent);
            else
                Percent = percent;
        }

        /// <summary>Handle the speed keys; true if one was pressed.</summary>
        public bool OnButtonsChanged()
        {
            if (!Context.IsPlayerFree)
                return false;
            ModConfig cfg = this.config();
            bool fine = this.input.IsDown(SButton.LeftShift) || this.input.IsDown(SButton.RightShift);
            int before = this.Current, after;
            if (cfg.SpeedFaster.JustPressed())
                after = Step(before, up: true, fine);
            else if (cfg.SpeedSlower.JustPressed())
                after = Step(before, up: false, fine);
            else if (cfg.SpeedReset.JustPressed())
                after = 100;
            else
                return false;
            this.Change(after);
            this.shownAt = Now;
            Game1.playSound(after == before ? "cancel" : after > before ? "drumkit6" : "drumkit1");
            return true;
        }

        /// <summary>What crossing one tile takes her now, in seconds; 0 while the game is paused.</summary>
        public static double SecondsPerTile(Farmer who)
        {
            // the speed is per frame, scaled by the frame's length; per millisecond it doesn't depend on the frame rate
            double ms = Game1.currentGameTime?.ElapsedGameTime.TotalMilliseconds ?? 0;
            double perMs = who.getMovementSpeed() / ms;
            if (who.movementDirections.Count > 1)
                perMs /= 0.707;   // diagonal steps are slowed to the same speed along the path
            return ms > 0 && perMs > 0 ? Game1.tileSize / perMs / 1000 : 0;
        }

        /// <summary>The tag over her head, for a moment after a change.</summary>
        public void Draw(SpriteBatch b)
        {
            double age = Now - this.shownAt;
            if (age > ShowSeconds || Game1.eventUp || Game1.activeClickableMenu != null)
                return;
            float alpha = (float)Math.Clamp((ShowSeconds - age) / FadeSeconds, 0, 1);

            Farmer who = Game1.player;
            bool running = who.running || who.isRidingHorse();
            double perTile = SecondsPerTile(who);
            if (perTile <= 0)
                return;
            string line1, line2 = "";
            if (this.trackSpeed() is int speed)
            {
                line1 = speed == 100 ? this.names.T("hud.speed.track.right") : Compare(this.names, speed);
                KeybindList reset = this.config().SpeedReset;
                if (speed != 100 && reset.IsBound)
                    line2 = this.names.T("hud.speed.track.reset", new { key = KeyName(reset) });
            }
            else
            {
                int bpm = (int)Math.Round(60 / (perTile * 4));       // a tile a sixteenth
                line1 = this.names.T("hud.speed", new { percent = Percent });
                line2 = this.names.T(running ? "hud.speed.run" : "hud.speed.walk",
                    new { seconds = perTile.ToString("0.00"), bpm });
            }

            SpriteFont font = Game1.smallFont;
            Vector2 s1 = font.MeasureString(line1), s2 = line2.Length > 0 ? font.MeasureString(line2) : Vector2.Zero;
            int w = (int)Math.Ceiling(Math.Max(s1.X, s2.X) / Scale) + 10;
            int h = (int)Math.Ceiling((s1.Y + s2.Y + 8) / Scale);
            int now = this.Current;
            Ramp acc = Ramp.Of(now == 100 ? "#4fcb86" : now > 100 ? "#ff82ad" : "#5b8def");
            Texture2D box = SpriteCache.Get($"speed:{w}:{h}:{acc.Hex}", () => Px.Box(w, h, 3, acc.O, Px.C("milk")));

            Vector2 head = Game1.GlobalToLocal(Game1.viewport, who.Position + new Vector2(32, -150));
            head = Utility.ModifyCoordinatesForUIScale(head);
            var pos = new Vector2((int)(head.X - w * Scale / 2f), (int)(head.Y - h * Scale));
            Color tint = Color.White * alpha;
            b.Draw(box, pos, null, tint, 0, Vector2.Zero, Scale, SpriteEffects.None, 1);
            b.DrawString(font, line1, pos + new Vector2((w * Scale - s1.X) / 2, 5), acc.D * alpha);
            if (line2.Length > 0)
                b.DrawString(font, line2, pos + new Vector2((w * Scale - s2.X) / 2, 5 + s1.Y - 2), Px.C("ink") * alpha);
        }
    }
}

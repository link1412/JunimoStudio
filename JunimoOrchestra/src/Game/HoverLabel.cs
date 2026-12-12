using System;
using System.Collections.Generic;
using System.Linq;
using JunimoOrchestra.Data;
using JunimoOrchestra.Songs;
using JunimoOrchestra.UI;
using JunimoOrchestra.UI.Pix;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using SObject = StardewValley.Object;

namespace JunimoOrchestra.Game
{
    /// <summary>A little name tag over the block under the cursor ("八音盒 · C4 E4 G4"), and the tiles it hears someone
    /// from, tinted on the ground (for a block a conductor stand laid, the one track tile it answers to). While the
    /// notes key is held, every block in view is tagged with its notes.</summary>
    internal sealed class HoverLabel
    {
        private const int Scale = 3;
        private const int TagLines = 2;
        private readonly SoundNames names;

        /// <summary>The tag lines of a block's settings (by their stored text), so they aren't read every frame.</summary>
        private readonly Dictionary<(int Family, string Settings), string[]> tags = new();
        private LocalizedContentManager.LanguageCode tagLanguage;    // drum names follow it

        public HoverLabel(SoundNames names)
        {
            this.names = names;
        }

        /// <summary>The hovered block's reach: the tiles straight across from it where stepping plays it, in its colour,
        /// fainter further out (drawn with the world, under the HUD).</summary>
        public void DrawReach(SpriteBatch b, int worldReach)
        {
            if (Game1.activeClickableMenu != null || Game1.eventUp || Game1.currentLocation == null)
                return;
            Vector2 tile = Game1.currentCursorTile;
            if (!Game1.currentLocation.objects.TryGetValue(tile, out SObject? obj) || Patches.BlockFamily(obj) is not Family family)
                return;
            if (Conductor.SetOffFrom(obj, out Point from))
            {
                Tint(b, from.X, from.Y, family.Accent, 0.34f);
                return;
            }
            int reach = BlockSettings.ReachOf(obj, worldReach);
            foreach ((int dx, int dy) in new[] { (0, -1), (1, 0), (0, 1), (-1, 0) })
            {
                for (int k = 1; k <= reach; k++)
                {
                    float alpha = 0.34f - 0.16f * (k - 1) / Math.Max(1, BlockSettings.MaxReach - 1);
                    Tint(b, (int)tile.X + dx * k, (int)tile.Y + dy * k, family.Accent, alpha);
                }
            }
        }

        private static void Tint(SpriteBatch b, int x, int y, Color accent, float alpha)
        {
            Vector2 at = Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64, y * 64));
            var r = new Rectangle((int)at.X + 2, (int)at.Y + 2, 60, 60);
            b.Draw(Game1.staminaRect, r, accent * alpha);
            Color edge = accent * Math.Min(1, alpha * 2.2f);   // a crisp rim, so it reads on any ground
            b.Draw(Game1.staminaRect, new Rectangle(r.X, r.Y, r.Width, 4), edge);
            b.Draw(Game1.staminaRect, new Rectangle(r.X, r.Bottom - 4, r.Width, 4), edge);
            b.Draw(Game1.staminaRect, new Rectangle(r.X, r.Y + 4, 4, r.Height - 8), edge);
            b.Draw(Game1.staminaRect, new Rectangle(r.Right - 4, r.Y + 4, 4, r.Height - 8), edge);
        }

        /// <summary>Tag every block in view with what it plays (drawn with the world, under the HUD).</summary>
        public void DrawAll(SpriteBatch b)
        {
            GameLocation? location = Game1.currentLocation;
            if (Game1.activeClickableMenu != null || Game1.eventUp || location == null)
                return;
            if (this.tagLanguage != LocalizedContentManager.CurrentLanguageCode || this.tags.Count > 4000)
            {
                this.tags.Clear();
                this.tagLanguage = LocalizedContentManager.CurrentLanguageCode;
            }

            SpriteFont font = Game1.smallFont;
            var view = Game1.viewport;
            // top row first, so a tag lies over the one above it
            for (int y = view.Y / 64 - 1; y <= (view.Y + view.Height) / 64 + 1; y++)
            {
                for (int x = view.X / 64 - 1; x <= (view.X + view.Width) / 64 + 1; x++)
                {
                    if (!location.objects.TryGetValue(new Vector2(x, y), out SObject? obj) || SongLibrary.IsSongBlock(obj)
                        || Patches.BlockFamily(obj) is not Family family)
                        continue;
                    this.Tag(b, font, this.TagOf(obj, family), family.Accent, Game1.GlobalToLocal(view, new Vector2(x * 64 + 32, y * 64 + 32)));
                }
            }
        }

        private string[] TagOf(SObject obj, Family family)
        {
            obj.modData.TryGetValue(BlockSettings.ModDataKey, out string? raw);
            (int, string) key = (family.Index, raw ?? "");
            if (this.tags.TryGetValue(key, out string[]? lines))
                return lines;

            BlockSettings s = BlockSettings.Read(obj, family);
            List<string> all = s.Notes.OrderBy(n => n.Delay).ThenBy(n => n.Pitch)
                .Select(n => (s.Bank == 128 ? this.names.Drum(n.Pitch) : null) ?? SoundNames.Note(n.Pitch))
                .ToList();
            lines = all.Count <= TagLines
                ? all.ToArray()
                : all.Take(TagLines - 1).Append($"+{all.Count - TagLines + 1}").ToArray();
            return this.tags[key] = lines;
        }

        private void Tag(SpriteBatch b, SpriteFont font, string[] lines, Color accent, Vector2 centre)
        {
            if (lines.Length == 0)
                return;
            const int line = 24, widest = 60;    // screen pixels at full size
            float width = lines.Max(l => font.MeasureString(l).X);
            float scale = Math.Clamp(widest / width, 0.6f, 1);
            int w = (int)Math.Ceiling(Math.Min(width * scale, widest * 1.6f) / Scale) + 4;
            int h = (int)Math.Ceiling((lines.Length * line + 4) * scale / Scale);
            Ramp acc = Ramp.Of(accent);
            Texture2D box = SpriteCache.Get($"tag:{w}:{h}:{acc.Hex}", () => Px.Box(w, h, 2, acc.O, Px.C("milk")));
            var pos = new Vector2((int)(centre.X - w * Scale / 2f), (int)(centre.Y - h * Scale / 2f));
            b.Draw(box, pos, null, Color.White * 0.94f, 0, Vector2.Zero, Scale, SpriteEffects.None, 1);
            float top = centre.Y - lines.Length * line * scale / 2f;
            for (int i = 0; i < lines.Length; i++)
            {
                Vector2 size = font.MeasureString(lines[i]) * scale;
                b.DrawString(font, lines[i], new Vector2((int)(centre.X - size.X / 2), (int)(top + i * line * scale + 2 * scale)),
                    Px.C("ink"), 0, Vector2.Zero, scale, SpriteEffects.None, 1);
            }
        }

        public void Draw(SpriteBatch b)
        {
            if (Game1.activeClickableMenu != null || Game1.eventUp || Game1.currentLocation == null)
                return;
            Vector2 tile = Game1.currentCursorTile;
            if (!Game1.currentLocation.objects.TryGetValue(tile, out SObject? obj) || Patches.BlockFamily(obj) is not Family family)
                return;

            BlockSettings s = BlockSettings.Read(obj, family);
            SpriteFont font = Game1.smallFont;
            string gap = font.MeasureString("A A").X - font.MeasureString("AA").X < 8 ? "  " : " "; // the zh font's space is very thin
            string notes = s.Notes.Count is > 0 and <= 4
                ? string.Join(gap, s.Notes.OrderBy(n => n.Delay).ThenBy(n => n.Pitch).Select(n => SoundNames.Note(n.Pitch)))
                : this.names.T("ui.label.notes").Replace("{{count}}", s.Notes.Count.ToString());
            string text = $"{this.names.Sounding(s.Bank, s.Program)}{gap}·{gap}{notes}";

            Vector2 size = font.MeasureString(text);
            int w = (int)Math.Ceiling(size.X / Scale) + 8;
            const int h = 11;
            Ramp acc = Ramp.Of(family.Accent);
            Texture2D box = SpriteCache.Get($"label:{w}:{acc.Hex}", () => Px.Box(w, h, 3, acc.O, Px.C("milk")));
            Texture2D tail = SpriteCache.Get($"labeltail:{acc.Hex}", () => PixImage.Grid(new[] { "OWWWO", ".OWO.", "..O.." },
                new System.Collections.Generic.Dictionary<char, Color> { ['O'] = acc.O, ['W'] = Px.C("milk") }));

            Vector2 anchor = Game1.GlobalToLocal(Game1.viewport, new Vector2(tile.X * 64 + 32, tile.Y * 64 - 8));
            anchor = Utility.ModifyCoordinatesForUIScale(anchor);
            var pos = new Vector2((int)(anchor.X - w * Scale / 2f), (int)(anchor.Y - (h + 2) * Scale));
            b.Draw(box, pos, null, Color.White, 0, Vector2.Zero, Scale, SpriteEffects.None, 1);
            b.Draw(tail, pos + new Vector2((w / 2 - 2) * Scale, (h - 1) * Scale), null, Color.White, 0, Vector2.Zero, Scale, SpriteEffects.None, 1);
            b.DrawString(font, text, pos + new Vector2((w * Scale - size.X) / 2, (h * Scale - size.Y) / 2 + 3), Px.C("ink"));
        }
    }
}

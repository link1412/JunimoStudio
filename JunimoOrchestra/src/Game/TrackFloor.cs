using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace JunimoOrchestra.Game
{
    /// <summary>Draws the Junimo track: the path by what it connects to, then a Junimo or a flower on alternate tiles.
    /// Hidden (<see cref="ModConfig.HideTrack"/>) it isn't drawn, though it works as before; it shows faintly while she
    /// holds something that lays or lifts it, so it can still be changed.</summary>
    internal static class TrackFloor
    {
        private const float Faint = 0.45f;

        public static void Draw(SpriteBatch b, Texture2D sheet, Flooring floor, byte neighbours, bool hidden)
        {
            float alpha = !hidden ? 1f : IsEditing(Game1.player) ? Faint : 0f;
            if (alpha == 0f)
                return;
            Vector2 tile = floor.Tile;
            Vector2 at = Game1.GlobalToLocal(Game1.viewport, tile * 64f);
            int index = Flooring.drawGuide[(byte)(neighbours & 0xF)];
            Layer(index % 16, index / 16, 1E-09f);
            Layer(((int)tile.X + (int)tile.Y) % 2 == 0 ? 1 : 2, 4, 2E-09f);    // the sheet's fifth row: the prints

            void Layer(int column, int row, float depth)
                => b.Draw(sheet, at, new Rectangle(column * 16, row * 16, 16, 16), Color.White * alpha, 0f, Vector2.Zero, 4f,
                    SpriteEffects.None, depth);
        }

        private static bool IsEditing(Farmer who)
            => who.CurrentItem is Pickaxe or Axe || who.CurrentItem?.QualifiedItemId == "(O)" + Conductor.TrackId;
    }
}

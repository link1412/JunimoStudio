using System.Collections.Generic;
using System.Linq;
using JunimoOrchestra.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.BigCraftables;
using StardewValley.GameData.FloorsAndPaths;
using StardewValley.GameData.Objects;

namespace JunimoOrchestra.Game
{
    /// <summary>Adds the instrument blocks to the game's item and recipe data, and serves our pictures as game assets,
    /// so a Content Patcher pack can edit them as well as a content pack for this mod replace them (see
    /// <see cref="CustomPacks"/>).</summary>
    internal sealed class ContentHooks
    {
        public const string BlocksTexture = "Mods/link1412.JunimoOrchestra/Blocks";
        public const string FxTexture = "Mods/link1412.JunimoOrchestra/Fx";
        public const string UiTexture = "Mods/link1412.JunimoOrchestra/UI";
        public const string ItemsTexture = "Mods/link1412.JunimoOrchestra/Items";
        public const string ClassicalTexture = "Mods/link1412.JunimoOrchestra/Classical";
        public const string BandTexture = "Mods/link1412.JunimoOrchestra/Band";
        public const string OrchestraTexture = "Mods/link1412.JunimoOrchestra/Orchestra";
        public const string TrackTexture = "Mods/link1412.JunimoOrchestra/Track";
        public const string ConductorTexture = "Mods/link1412.JunimoOrchestra/Conductor";

        /// <summary>Each picture's asset and its file in assets/textures (and a content pack's textures).</summary>
        private static readonly (string Asset, string File)[] Textures =
        {
            (BlocksTexture, "blocks.png"), (FxTexture, "fx.png"), (UiTexture, "ui.png"), (ItemsTexture, "items.png"),
            (ClassicalTexture, "junimo_classical.png"), (BandTexture, "junimo_blocks.png"), (OrchestraTexture, "orchestra.png"),
            (TrackTexture, "track.png"), (ConductorTexture, "conductor.png"),
        };

        /// <summary>The track's and the conductor stand's recipes: 100 tiles of track, one stand.</summary>
        private const string TrackRecipe = "388 5 771 5", ConductorRecipe = "388 20 771 20";

        /// <summary>Text for game text tokens, e.g. a sign's "[LocalizedText Mods\link1412.JunimoOrchestra\Strings:sign.elise]":
        /// the i18n keys starting "sign.", in the player's language.</summary>
        public const string StringsAsset = "Mods/link1412.JunimoOrchestra/Strings";

        private readonly IModHelper helper;
        private readonly CustomPacks packs;

        public ContentHooks(IModHelper helper, CustomPacks packs)
        {
            this.helper = helper;
            this.packs = packs;
            helper.Events.Content.AssetRequested += this.OnAssetRequested;
            helper.Events.Content.LocaleChanged += (_, _) =>
            {
                helper.GameContent.InvalidateCache("Data/Objects");
                helper.GameContent.InvalidateCache("Data/BigCraftables");
                helper.GameContent.InvalidateCache("Data/CraftingRecipes");
                helper.GameContent.InvalidateCache(StringsAsset);
            };
        }

        /// <summary>The track's sheet with the game's own Junimo, in the path's greens, pressed into its print cell and its
        /// icon (the first two of the fifth row). A content pack's sheet is used as it is.</summary>
        private Texture2D TrackSheet(string file)
        {
            Texture2D sheet = this.packs.Texture(file, out bool isOurs);
            if (!isOurs)
                return sheet;
            Color outline = new(0x4f, 0x70, 0x33), shade = new(0x9c, 0xcf, 0x6a), body = new(0xb9, 0xe2, 0x8a),
                shine = new(0xd9, 0xf4, 0xb0), cheek = new(0xef, 0xa5, 0xa0);
            var face = new Color[16 * 16];
            this.helper.GameContent.Load<Texture2D>("Characters/Junimo").GetData(0, new Rectangle(0, 0, 16, 16), face, 0, face.Length);
            var pixels = new Color[sheet.Width * sheet.Height];
            sheet.GetData(pixels);
            // A small one, so it sits inside the path's rim: the game's frame without its feet and arms, and with most of
            // its plain middle taken out.
            int[] rows = { 2, 3, 4, 5, 6, 8, 11, 12, 13, 14 }, columns = { 2, 4, 5, 6, 7, 8, 9, 10, 11, 13 };
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < columns.Length; x++)
                {
                    Color p = face[rows[y] * 16 + columns[x]];
                    if (p.A == 0)
                        continue;
                    int light = (p.R + p.G + p.B) / 3;
                    Color colour = p.R > p.G + 25 ? cheek : light < 90 ? outline : light < 170 ? shade : light < 225 ? body : shine;
                    int at = (64 + 3 + y) * sheet.Width + 3 + x;
                    pixels[at] = colour;         // the item's icon
                    pixels[at + 16] = colour;    // the print
                }
            var pressed = new Texture2D(Game1.graphics.GraphicsDevice, sheet.Width, sheet.Height);
            pressed.SetData(pixels);
            return pressed;
        }

        public string FamilyName(Family family) => this.helper.Translation.Get($"family.{family.Key}.name");

        public string ItemName(Family family) => this.helper.Translation.Get("item.name", new { family = this.FamilyName(family) });

        public string ItemName(JunimoKind kind) => this.helper.Translation.Get($"item.junimo.{kind.Key}.name");

        /// <summary>What a placed block is called: a Junimo item's name if it was placed as one.</summary>
        public string ItemName(Family family, string? look)
            => JunimoKinds.All.FirstOrDefault(k => k.Look == look) is JunimoKind kind ? this.ItemName(kind) : this.ItemName(family);

        private void OnAssetRequested(object? sender, AssetRequestedEventArgs e)
        {
            foreach ((string asset, string file) in Textures)
            {
                // low: a Content Patcher "Load" of the whole picture wins over ours
                if (e.NameWithoutLocale.IsEquivalentTo(asset))
                {
                    e.LoadFrom(() => asset == TrackTexture ? this.TrackSheet(file) : this.packs.Texture(file), AssetLoadPriority.Low);
                    return;
                }
            }
            if (e.NameWithoutLocale.IsEquivalentTo(StringsAsset))
            {
                e.LoadFrom(() => this.helper.Translation.GetTranslations()
                    .Where(t => t.Key.StartsWith("sign.", System.StringComparison.Ordinal))
                    .ToDictionary(t => t.Key, t => t.ToString()), AssetLoadPriority.Exclusive);
            }
            else if (e.NameWithoutLocale.IsEquivalentTo("Data/Objects"))
            {
                e.Edit(asset =>
                {
                    IDictionary<string, ObjectData> data = asset.AsDictionary<string, ObjectData>().Data;
                    ObjectData Item(string id, string name, string description, string texture, int sprite) => new()
                    {
                        Name = id,
                        DisplayName = name,
                        Description = description,
                        Type = "Crafting",
                        Category = 0,
                        Price = 0,
                        Texture = texture,
                        SpriteIndex = sprite,
                        Edibility = -300,
                        CanBeGivenAsGift = false,
                        ExcludeFromShippingCollection = true,
                        ExcludeFromRandomSale = true,
                        ExcludeFromFishingCollection = true,
                        ContextTags = new List<string> { "junimo_orchestra_block", "not_giftable" }
                    };
                    foreach (Family family in Families.All)
                        data[family.ItemId] = Item(family.ItemId, this.ItemName(family), this.helper.Translation.Get("item.desc"), BlocksTexture, family.Index);
                    foreach (JunimoKind kind in JunimoKinds.All)
                        data[kind.ItemId] = Item(kind.ItemId, this.ItemName(kind), this.helper.Translation.Get($"item.junimo.{kind.Key}.desc"), ItemsTexture, kind.Index);
                    ObjectData track = Item(Conductor.TrackId, this.helper.Translation.Get("item.track.name"),
                        this.helper.Translation.Get("item.track.desc"), TrackTexture, 16);    // the icon under the 4x4 tiles
                    track.ContextTags = new List<string> { "not_giftable" };
                    data[Conductor.TrackId] = track;
                });
            }
            else if (e.NameWithoutLocale.IsEquivalentTo("Data/BigCraftables"))
            {
                e.Edit(asset => asset.AsDictionary<string, BigCraftableData>().Data[Conductor.MachineId] = new BigCraftableData
                {
                    Name = Conductor.MachineId,
                    DisplayName = this.helper.Translation.Get("item.conductor.name"),
                    Description = this.helper.Translation.Get("item.conductor.desc"),
                    Texture = ConductorTexture,
                    SpriteIndex = 0
                });
            }
            else if (e.NameWithoutLocale.IsEquivalentTo("Data/FloorsAndPaths"))
            {
                e.Edit(asset => asset.AsDictionary<string, FloorPathData>().Data[Conductor.TrackId] = new FloorPathData
                {
                    Id = Conductor.TrackId,
                    ItemId = Conductor.TrackId,
                    Texture = TrackTexture,
                    Corner = Point.Zero,
                    WinterTexture = TrackTexture,
                    WinterCorner = Point.Zero,
                    PlacementSound = "woodyStep",
                    RemovalSound = "axchop",
                    RemovalDebrisType = 12,
                    FootstepSound = "woodyStep",
                    ConnectType = FloorPathConnectType.Path,
                    ShadowType = FloorPathShadowType.None,
                    FarmSpeedBuff = 0f
                });
            }
            else if (e.NameWithoutLocale.IsEquivalentTo("Data/CraftingRecipes"))
            {
                e.Edit(asset =>
                {
                    IDictionary<string, string> data = asset.AsDictionary<string, string>().Data;
                    // ingredients/unused/yield/big craftable/unlock (ours, see ModEntry.LearnRecipes)/display name
                    foreach (Family family in Families.All)
                        data[family.ItemId] = $"{Families.BlockRecipe}/Home/{family.ItemId} {Families.CraftYield}/false/null/{this.ItemName(family)}";
                    foreach (JunimoKind kind in JunimoKinds.All)   // free: the Junimos' thanks
                        data[kind.ItemId] = $"{JunimoKinds.NoIngredients}/Home/{kind.ItemId} {Families.CraftYield}/false/null/{this.ItemName(kind)}";
                    data[Conductor.TrackId] = $"{TrackRecipe}/Home/{Conductor.TrackId} {Families.CraftYield}/false/null/{this.helper.Translation.Get("item.track.name")}";
                    data[Conductor.MachineId] = $"{ConductorRecipe}/Home/{Conductor.MachineId}/true/null/{this.helper.Translation.Get("item.conductor.name")}";
                });
            }
        }
    }
}

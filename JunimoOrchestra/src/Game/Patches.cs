using System;
using HarmonyLib;
using JunimoOrchestra.Data;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace JunimoOrchestra.Game
{
    /// <summary>Harmony hooks into vanilla objects. Kept tiny: each one hands off to <see cref="ModEntry"/>.</summary>
    internal static class Patches
    {
        private static ModEntry mod = null!;

        public static void Apply(ModEntry entry)
        {
            mod = entry;
            var harmony = new Harmony(entry.ModManifest.UniqueID);
            harmony.Patch(
                AccessTools.Method(typeof(SObject), nameof(SObject.checkForAction)),
                prefix: new HarmonyMethod(typeof(Patches), nameof(CheckForAction_Prefix)));
            harmony.Patch(
                AccessTools.Method(typeof(SObject), nameof(SObject.draw), new[] { typeof(SpriteBatch), typeof(int), typeof(int), typeof(float) }),
                prefix: new HarmonyMethod(typeof(Patches), nameof(Draw_Prefix)));
            harmony.Patch(
                AccessTools.Method(typeof(Item), nameof(Item.canStackWith)),
                postfix: new HarmonyMethod(typeof(Patches), nameof(CanStackWith_Postfix)));
            harmony.Patch(
                AccessTools.Method(typeof(SObject), nameof(SObject.performToolAction)),
                prefix: new HarmonyMethod(typeof(Patches), nameof(PerformToolAction_Prefix)));
            harmony.Patch(
                AccessTools.Method(typeof(Farmer), nameof(Farmer.getMovementSpeed)),
                postfix: new HarmonyMethod(typeof(Patches), nameof(GetMovementSpeed_Postfix)));
            harmony.Patch(
                AccessTools.Method(typeof(SObject), nameof(SObject.placementAction)),
                prefix: new HarmonyMethod(typeof(Patches), nameof(PlacementAction_Prefix)));
            harmony.Patch(
                AccessTools.Method(typeof(Flooring), nameof(Flooring.draw), new[] { typeof(SpriteBatch) }),
                prefix: new HarmonyMethod(typeof(Patches), nameof(FlooringDraw_Prefix)));
            harmony.Patch(
                AccessTools.Constructor(typeof(CraftingRecipe), new[] { typeof(string), typeof(bool) }),
                postfix: new HarmonyMethod(typeof(Patches), nameof(CraftingRecipe_Postfix)));
        }

        /// <summary>The Junimo track is drawn by <see cref="TrackFloor"/>: its prints, and hiding it.</summary>
        private static bool FlooringDraw_Prefix(Flooring __instance, SpriteBatch spriteBatch, byte ___neighborMask)
        {
            if (__instance.whichFloor.Value != Conductor.TrackId)
                return true;
            try
            {
                TrackFloor.Draw(spriteBatch, mod.TrackSheet, __instance, ___neighborMask, mod.Config.HideTrack);
                return false;
            }
            catch (Exception ex)
            {
                mod.Monitor.LogOnce($"Drawing the Junimo track failed: {ex}", LogLevel.Error);
                return true;
            }
        }

        /// <summary>A Junimo's recipe takes nothing (see <see cref="JunimoKinds.NoIngredients"/>).</summary>
        private static void CraftingRecipe_Postfix(CraftingRecipe __instance)
        {
            if (JunimoKinds.FromItemId(__instance.name) != null)
                __instance.recipeList.Clear();
        }

        /// <summary>A Junimo item is placed as a block (<see cref="Families.JunimoStart"/>) with its look; the stack it came
        /// from goes down by one as for any placed item.</summary>
        private static bool PlacementAction_Prefix(SObject __instance, GameLocation location, int x, int y, Farmer who, ref bool __result)
        {
            try
            {
                if (__instance.bigCraftable.Value || JunimoKinds.FromItemId(__instance.ItemId) is not JunimoKind kind)
                    return true;
                Family family = Families.JunimoStart;
                var block = ItemRegistry.Create<SObject>(family.QualifiedItemId);
                BlockSettings settings = BlockSettings.CreateDefault(family);
                settings.Look = kind.Look;
                settings.Write(block);
                __result = block.placementAction(location, x, y, who);
                return false;
            }
            catch (Exception ex)
            {
                mod.Monitor.Log($"placementAction failed: {ex}", LogLevel.Error);
                return true;
            }
        }

        /// <summary>The player's own speed setting (<see cref="MoveSpeed"/>), outside cutscenes. On a track a conductor
        /// stand has laid, the speed it was laid for instead, so the blocks' timing holds.</summary>
        private static void GetMovementSpeed_Postfix(Farmer __instance, ref float __result)
        {
            if (!__instance.IsLocalPlayer || Game1.eventUp || __result <= 0)
                return;
            if (mod.Conductor.TrackUnder(__instance) is { } track)
                __result = track.Pace * track.Speed / 100f * (__instance.movementDirections.Count > 1 ? 0.707f : 1f);
            else if (MoveSpeed.Percent != 100)
                __result *= MoveSpeed.Percent / 100f;
        }

        /// <summary>The block family for a placed/held object, or null if it isn't one of ours.</summary>
        public static Family? BlockFamily(Item? item)
            => item is SObject obj && !obj.bigCraftable.Value && item.TypeDefinitionId == "(O)" ? Families.FromItemId(item.ItemId) : null;

        private static bool CheckForAction_Prefix(SObject __instance, Farmer who, bool justCheckingForActivity, ref bool __result)
        {
            try
            {
                if (Conductor.IsMachine(__instance))
                {
                    if (!justCheckingForActivity)
                        mod.OnConductorActivated(__instance, who);
                    __result = true;
                    return false;
                }
                Family? family = BlockFamily(__instance);
                if (family == null || __instance.isTemporarilyInvisible)
                    return true;
                if (!justCheckingForActivity)
                    mod.OnBlockActivated(__instance, family, who);
                __result = true;
                return false;
            }
            catch (Exception ex)
            {
                mod.Monitor.Log($"checkForAction failed: {ex}", LogLevel.Error);
                return true;
            }
        }

        private static bool Draw_Prefix(SObject __instance, SpriteBatch spriteBatch, int x, int y, float alpha)
        {
            Family? family = BlockFamily(__instance);
            if (family == null)
                return true;
            if (__instance.isTemporarilyInvisible)
                return false;
            if (Game1.eventUp && Game1.CurrentEvent?.isTileWalkedOn(x, y) == true)
                return false;
            try
            {
                float grow = mod.Construction.Grow(__instance.Location, new Vector2(x, y));
                if (grow > 0)    // else its Junimo hasn't built it yet
                    mod.Visuals.Draw(__instance, family, spriteBatch, x, y, alpha, grow);
                return false;
            }
            catch (Exception ex)
            {
                mod.Monitor.LogOnce($"Block draw failed, falling back to vanilla: {ex}", LogLevel.Error);
                return true;
            }
        }

        /// <summary>
        /// Knocking a block loose with a pickaxe/axe: vanilla drops a brand-new item by ID, which would forget the
        /// tune. Drop a copy of this block instead (getOne keeps modData) and tell the tool nothing else is needed.
        /// </summary>
        private static bool PerformToolAction_Prefix(SObject __instance, Tool t, ref bool __result)
        {
            try
            {
                bool stand = Conductor.IsMachine(__instance);
                if ((BlockFamily(__instance) == null && !stand) || t == null || t is MeleeWeapon || !t.isHeavyHitter() || __instance.isTemporarilyInvisible)
                    return true;
                GameLocation? location = __instance.Location;
                if (location == null)
                    return true;
                Vector2 tile = __instance.TileLocation;
                location.playSound("hammer", tile);
                // A stand takes the blocks it laid with it: set down somewhere else, it couldn't reach them to clear them.
                // It keeps its song. (One never opened has nothing to clear, and stays stackable with new ones.)
                if (stand && __instance.modData.ContainsKey(ConductorSettings.ModDataKey))
                {
                    int cleared = mod.Conductor.Clear(location, __instance, ConductorSettings.Read(__instance));
                    if (cleared > 0)
                        Game1.addHUDMessage(new HUDMessage(mod.Names.T("conductor.cleared", new { count = cleared }), HUDMessage.newQuest_type));
                }
                Item dropped = __instance.getOne();
                // a block in hand is the player's own, no longer part of the track a stand may clear
                dropped.modData.Remove(Conductor.BlockKey);
                dropped.modData.Remove(Conductor.FromKey);    // it answers to whoever steps beside it again
                location.debris.Add(new Debris(dropped, tile * 64f + new Vector2(32f, 32f)));
                __instance.performRemoveAction();
                location.objects.Remove(tile);
                if (stand)
                    mod.Conductor.Invalidate();
                else
                    mod.Player.StopBlock(location, tile);
                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                mod.Monitor.Log($"performToolAction failed: {ex}", LogLevel.Error);
                return true;
            }
        }

        /// <summary>Blocks tuned differently shouldn't merge into one stack (picked-up blocks keep their tune).</summary>
        private static void CanStackWith_Postfix(Item __instance, ISalable other, ref bool __result)
        {
            if (!__result || other is not Item item)
                return;
            if (Conductor.IsMachine(__instance))
            {
                __instance.modData.TryGetValue(ConductorSettings.ModDataKey, out string? standA);
                item.modData.TryGetValue(ConductorSettings.ModDataKey, out string? standB);
                __result = standA == standB;
                return;
            }
            if (BlockFamily(__instance) == null)
                return;
            __instance.modData.TryGetValue(BlockSettings.ModDataKey, out string? a);
            item.modData.TryGetValue(BlockSettings.ModDataKey, out string? b);
            __instance.modData.TryGetValue(Songs.SongLibrary.ModDataKey, out string? songA);
            item.modData.TryGetValue(Songs.SongLibrary.ModDataKey, out string? songB);
            if (a != b || songA != songB)
                __result = false;
        }
    }
}

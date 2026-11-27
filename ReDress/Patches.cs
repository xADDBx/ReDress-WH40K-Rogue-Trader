using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Area;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Persistence;
using Kingmaker.Items.Slots;
using Kingmaker.ResourceLinks;
using Kingmaker.UI.DollRoom;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Parts;
using Kingmaker.Utility.DotNetExtensions;
using Kingmaker.View;
using Kingmaker.View.Equipment;
using Kingmaker.View.Mechanics.Entities;
using Kingmaker.Visual.CharacterSystem;
using RogueTrader.Code.ShaderConsts;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using UnityEngine;
using static ReDress.Main;

namespace ReDress;
[HarmonyPatch]
public static class Patches {
    private static bool m_IsCurrentlyLoadingGame = false;
    private static string? m_CurrentUid;
    [ThreadStatic]
    private static Character? m_CharacterBeingUpdated;
    private static (EntityPartStorage.CustomColorTex?, EntityPartStorage.CustomColorTex?, EntityPartStorage.CustomColorTex?) m_CustomOverride = (null, null, null);
    private static bool m_IsPreviewCharacter = false;
    private static Dictionary<string, HashSet<EquipmentEntity>> m_CachedLinks = new();
    internal static bool IsOutfitColoured = false;
    [HarmonyPatch(typeof(AbstractUnitEntityView), nameof(AbstractUnitEntityView.SetupCharacterAvatar)), HarmonyPrefix]
    private static void AbstractUnitEntityView_SetupCharacterAvatar(Character character, AbstractUnitEntityView __instance) {
        if (character != null) {
            try {
                Helpers.UIdCache.Add(character, __instance.UniqueId);
            } catch (ArgumentException) { }
        }
    }
    [HarmonyPatch(typeof(DollData), nameof(DollData.CreateUnitView)), HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> DollData_CreateUnitView(IEnumerable<CodeInstruction> instructions) {
        var method = AccessTools.Method(typeof(Character), nameof(Character.RemoveAllEquipmentEntities));
        foreach (var inst in instructions) {
            yield return inst;
            if (inst.Calls(method)) {
                yield return new(OpCodes.Ldloc_3);
                yield return CodeInstruction.Call((Character c) => SaveCharacterForId(c));
            }
        }
    }
    private static void SaveCharacterForId(Character c) {
        if (m_CurrentUid != null && c != null) {
            try {
                Helpers.UIdCache.Add(c, m_CurrentUid);
            } catch (ArgumentException) { }
        }
    }
    [HarmonyPatch(typeof(PartUnitViewSettings), nameof(PartUnitViewSettings.Instantiate)), HarmonyPrefix]
    private static void PartUnitViewSettings_Instantiate_Pre(PartUnitViewSettings __instance) {
        m_CurrentUid = __instance.Owner.UniqueId;
    }
    [HarmonyPatch(typeof(PartUnitViewSettings), nameof(PartUnitViewSettings.Instantiate)), HarmonyPostfix]
    private static void PartUnitViewSettings_Instantiate(PartUnitViewSettings __instance, ref UnitEntityView __result) {
        m_CurrentUid = Helpers.GetUIdFromUnit(__instance.Owner)!;
#if DEBUG
        Log.Log($"Check for unit: {__instance.Owner.Name}-{m_CurrentUid}");
#endif
        EntityPartStorage.perSave.AddClothes.TryGetValue(m_CurrentUid, out var outfitIds);
        EntityPartStorage.perSave.IncludeByName.TryGetValue(m_CurrentUid, out var includeIds);
        EntityPartStorage.perSave.ExcludeByName.TryGetValue(m_CurrentUid, out var excludeIds);
        EntityPartStorage.perSave.NakedFlag.TryGetValue(m_CurrentUid, out var nakedFlag);
        if (outfitIds?.Count > 0 || includeIds?.Count > 0 || excludeIds?.Count > 0) {
#if DEBUG
            Log.Log("Found Overrides. Changing UnitEntityView.");
#endif
            var charac = __result.GetComponent<Character>();
            if (charac != null) {
                if (excludeIds?.Count > 0) {
                    foreach (var ee in charac.EquipmentEntities.ToArray()) {
                        if (excludeIds.Contains(ee.name)) {
                            charac.EquipmentEntities.Remove(ee);
                            charac.EquippedItemsEntities.Remove(ee);
                        }
                    }
                    foreach (var eel in charac.SavedEquipmentEntities.ToArray()) {
                        eel.Load();
                        string? key = eel.m_Handle?.Object?.name;
                        if (key == null) {
                            Log.Log($"Error trying to check Excludes for unit {__instance.Owner} for eel: {eel.m_Handle?.AssetId ?? "null"}");
                        } else {
                            if (excludeIds.Contains(key)) {
                                charac.SavedEquipmentEntities.Remove(eel);
                            }
                        }
                    }
                }
                if (!m_CachedLinks.ContainsKey(m_CurrentUid)) {
                    m_CachedLinks[m_CurrentUid] = new();
                }
                if (outfitIds?.Count > 0 || nakedFlag) {
                    foreach (var job in Helpers.JobClothesIDs.Values) {
                        var kee = ResourcesLibrary.BlueprintsCache.Load(job) as KingmakerEquipmentEntity;
                        if (kee == null) {
                            Log.Log($"Error, null KEE for job clothes {job}");
                        } else {
                            foreach (var entry in kee.m_MaleArray) {
                                charac.RemoveEquipmentEntity(entry);
                                m_CachedLinks[m_CurrentUid].Add(entry.Load());
                            }
                            foreach (var entry in kee.m_FemaleArray) {
                                charac.RemoveEquipmentEntity(entry);
                                m_CachedLinks[m_CurrentUid].Add(entry.Load());
                            }
                        }
                    }
                }
                if (outfitIds?.Count > 0) {
                    foreach (var id in outfitIds) {
                        var eel = new EquipmentEntityLink() { AssetId = id };
                        charac.EquipmentEntitiesForPreload.Add(eel);
                        var ee = eel.Load();
                        m_CachedLinks[m_CurrentUid].Remove(ee);
                        charac.AddEquipmentEntity(ee);
                    }
                }
                if (includeIds?.Count > 0) {
                    foreach (var id in includeIds) {
                        var eel = new EquipmentEntityLink() { AssetId = id };
                        charac.EquipmentEntitiesForPreload.Add(eel);
                        var ee = eel.Load();
                        m_CachedLinks[m_CurrentUid].Remove(ee);
                        charac.AddEquipmentEntity(ee);
                    }
                }
            }
        }
    }
    [HarmonyPatch(typeof(Character), nameof(Character.ShouldHideBodyPartFromEquippedItem)), HarmonyPostfix]
    private static void Character_ShouldHideBodyPartFromEquippedItem_Patch(BodyPart bodyPart, EquipmentEntity fromEntity, ref bool __result, Character __instance) {
        var uid = Helpers.GetUIdFromCharacter(__instance);
        if (string.IsNullOrEmpty(uid)) {
            return;
        }
        var eeName = fromEntity.name ?? fromEntity.ToString();

        if (string.IsNullOrEmpty(eeName) || !EntityPartStorage.perSave.ExcludeBodyPartByName.TryGetValue(uid!, out var overrides) ||
            !overrides.TryGetValue(eeName, out var toExclude)) {
            return;
        }

        if (toExclude.Contains(bodyPart.GetBodyPartMapping()!)) {
            __result = true;
        }
    }
    [HarmonyPatch(typeof(Character), nameof(Character.UpdateCharacter)), HarmonyPrefix]
    private static void Character_UpdateCharacter_Pre(Character __instance) {
        m_CharacterBeingUpdated = __instance;
    }
    [HarmonyPatch(typeof(Character), nameof(Character.UpdateCharacter)), HarmonyFinalizer]
    private static void Character_UpdateCharacter_Fin() {
        m_CharacterBeingUpdated = null;
    }
    // A leg augmentation auto-hides the character's natural Feet/KneeCops/LowerLegs so the mechanical leg can replace them.
    // Recompute the mask skipping any augment parts ReDress is hiding so the natural leg reappears.
    private const BodyPartType LegAutoHideGroup = BodyPartType.Feet | BodyPartType.KneeCops | BodyPartType.LowerLegs;
    [HarmonyPatch(typeof(Character), nameof(Character.ComputeAugmentAutoHideMask)), HarmonyPostfix]
    private static void Character_ComputeAugmentAutoHideMask_Patch(EquipmentEntity aug, ref BodyPartType __result) {
        var c = m_CharacterBeingUpdated;
        if (c == null || aug == null || __result == (BodyPartType)0L) {
            return;
        }
        var uid = Helpers.GetUIdFromCharacter(c);
        if (string.IsNullOrEmpty(uid)) {
            return;
        }
        var eeName = aug.name ?? aug.ToString();
        if (string.IsNullOrEmpty(eeName)) {
            return;
        }
        if (EntityPartStorage.perSave.ExcludeByName.TryGetValue(uid!, out var wholeExcluded) && wholeExcluded.Contains(eeName)) {
            __result = (BodyPartType)0L;
            return;
        }
        if (!EntityPartStorage.perSave.ExcludeBodyPartByName.TryGetValue(uid!, out var overrides) || !overrides.TryGetValue(eeName, out var hiddenParts) || hiddenParts.Count == 0) {
            return;
        }
        var exclude = false;
        foreach (var bodyPart in aug.BodyParts) {
            if (hiddenParts.Contains(bodyPart.GetBodyPartMapping()!)) {
                __result &= ~bodyPart.Type;
                exclude = true;
            }
        }
        if (exclude) {
            __result &= ~BodyPartType.Feet & ~BodyPartType.KneeCops & ~BodyPartType.LowerLegs;
        }
    }
    [HarmonyPatch(typeof(EquipmentEntity), nameof(EquipmentEntity.RepaintTextures), [typeof(EquipmentEntity.PaintedTextures), typeof(int), typeof(int)]), HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> EquipmentEntity_RepaintTextures_ExcludeBodyPartsTranspiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator) {
        var bodyPartsField = AccessTools.Field(typeof(EquipmentEntity), nameof(EquipmentEntity.BodyParts));
        foreach (var inst in instructions) {
            yield return inst;

            if (inst.LoadsField(bodyPartsField)) {

                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call((List<BodyPart> parts, EquipmentEntity __instance) => MaybeFilterBodyParts(parts, __instance));
            }
        }
    }
    private static List<BodyPart> MaybeFilterBodyParts(List<BodyPart> parts, EquipmentEntity __instance) {
        var eeName = __instance.name ?? __instance.ToString();

        if (string.IsNullOrEmpty(m_CurrentUid) || string.IsNullOrEmpty(eeName) ||
            !EntityPartStorage.perSave.ExcludeBodyPartByName.TryGetValue(m_CurrentUid!, out var overrides) ||
            !overrides.TryGetValue(eeName, out var toExclude)) {
            return parts;
        }

        var filtered = new List<BodyPart>(parts.Count);
        foreach (var part in parts) {
            if (!toExclude.Contains(part.GetBodyPartMapping()!)) {
                filtered.Add(part);
            }
        }

        return filtered;
    }

    [HarmonyPatch(typeof(EquipmentEntity), nameof(EquipmentEntity.RepaintTextures), [typeof(EquipmentEntity.PaintedTextures), typeof(int), typeof(int)]), HarmonyPrefix]
    private static void EquipmentEntity_RepaintTextures(EquipmentEntity __instance, EquipmentEntity.PaintedTextures paintedTextures, ref int primaryRampIndex, ref int secondaryRampIndex) {
        m_CustomOverride = (null, null, null);
        if (m_IsPreviewCharacter && LiveEEPreview.TryGetRampPreview(__instance.name ?? __instance.ToString(), out var previewPair)) {
            primaryRampIndex = previewPair.Primary;
            secondaryRampIndex = previewPair.Secondary;
            return;
        }
        if (m_CurrentUid == null) {
#if DEBUG
            Log.Log(new System.Diagnostics.StackTrace().ToString());
#endif
            return;
        }
        if (EntityPartStorage.perSave.RampOverrideByName.TryGetValue(m_CurrentUid, out var overrides)) {
            var eeName = __instance.name ?? __instance.ToString();
            if (eeName == null) {
#if DEBUG
                Log.Log(new System.Diagnostics.StackTrace().ToString());
#endif
                return;
            }
            if (overrides.TryGetValue(eeName, out var pair)) {
                primaryRampIndex = pair.PrimaryIndex;
                secondaryRampIndex = pair.SecondaryIndex;
            }
        }
        if (EntityPartStorage.perSave.CustomColorsByName.TryGetValue(m_CurrentUid, out var overrides2)) {
            var eeName = __instance.name ?? __instance.ToString();
            if (eeName == null) {
#if DEBUG
                Log.Log(new System.Diagnostics.StackTrace().ToString());
#endif
                return;
            }
            if (overrides2.TryGetValue(eeName, out var customColor)) {
                m_CustomOverride = (customColor.Item1, customColor.Item2, customColor.Item3);
            }
        }
    }

    [HarmonyPatch(typeof(CharacterTextureDescription), nameof(CharacterTextureDescription.Repaint))]
    private static class CharacterTextureDescription_Repaint_Patch {
        private static Texture2D? m_PrimTex = null;
        private static Texture2D? m_SecTex = null;
        private static Texture2D? m_MainTex = null;
        [HarmonyPrefix]
        private static void RepaintPre(CharacterTextureDescription __instance, RenderTexture rtToPaint, ref Texture2D primaryRamp, ref Texture2D secondaryRamp) {
            var ov = m_CustomOverride;
            m_PrimTex = primaryRamp;
            m_SecTex = secondaryRamp;
            m_MainTex = __instance.ActiveTexture;
            if (ov.Item1 != null) {
                primaryRamp = ov.Item1.MakeTex();
            }
            if (ov.Item2 != null) {
                secondaryRamp = ov.Item2.MakeTex();
            }
            if (ov.Item3 != null) {
                __instance.ActiveTexture = ov.Item3.MakeTex();
            }
        }

        [HarmonyPostfix]
        private static void RepaintPost(CharacterTextureDescription __instance, ref Texture2D primaryRamp, ref Texture2D secondaryRamp) {
            primaryRamp = m_PrimTex!;
            secondaryRamp = m_SecTex!;
            __instance.ActiveTexture = m_MainTex;
            m_PrimTex = null;
            m_SecTex = null;
            m_MainTex = null;
        }
    }

    [HarmonyPatch(typeof(Character))]
    private static class Character_Patch {
        [HarmonyPatch(nameof(Character.AddEquipmentEntity), [typeof(EquipmentEntity), typeof(bool), typeof(bool), typeof(ItemSlot)]), HarmonyPrefix]
        private static bool AddEquipmentEntity(Character __instance, EquipmentEntity ee) {
            if (LiveEEPreview.BypassAddFilter) {
                return true;
            }
            try {
                var uniqueId = Helpers.GetUIdFromCharacter(__instance);
                if (uniqueId == null) {
                    return true;
                }
                EntityPartStorage.perSave.AddClothes.TryGetValue(uniqueId, out var ids);
                EntityPartStorage.perSave.NakedFlag.TryGetValue(uniqueId, out var nakedFlag);
                if (ids?.Count > 0 || nakedFlag) {
                    m_CachedLinks.TryGetValue(uniqueId, out var defaultClothes);
                    if (defaultClothes?.Contains(ee) ?? false) {
                        return false;
                    }
                }
                EntityPartStorage.perSave.ExcludeByName.TryGetValue(uniqueId, out var excludeIds);
                if (excludeIds?.Count > 0) {
                    if (excludeIds.Contains(ee.name)) {
                        return false;
                    }
                }
            } catch (Exception e) {
                Log.Log(e.ToString());
            }
            return true;
        }
        [HarmonyPatch(nameof(Character.ColorizeOutfitPart)), HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ColorizeOutfitPart(IEnumerable<CodeInstruction> instructions) {
            var method = AccessTools.PropertySetter(typeof(Renderer), nameof(Renderer.sharedMaterials));
            var insts = instructions.ToArray();
            for (var i = 0; i < insts.Length; i++) {
                yield return insts[i];
                if (insts[i].Calls(method)) {
                    yield return insts[i - 1];
                    yield return new(OpCodes.Ldarg_0);
                    yield return new(OpCodes.Ldarg_2);
                    yield return CodeInstruction.Call((Material[] mats, Character c, EquipmentEntity ee) => Helpers.ColourOutfitPart(mats, c, ee));
                }
            }
        }
        [HarmonyPatch(nameof(Character.ColorizeOutfitPart)), HarmonyPostfix]
        private static void ColorizeOutfitPart_Post(Character __instance, EquipmentEntity.OutfitPart outfitPart, GameObject newOutfitObject, EquipmentEntity ee) {
            if (IsOutfitColoured) {
                IsOutfitColoured = false;
            } else {
                // Case: Base game doesn't try to clorize the outfit (e.g. because ramps are not set)
                var renderer = newOutfitObject.GetComponentInChildren<Renderer>();
                if (renderer != null && !__instance.ColorizedOutfitParts.Contains(renderer)) {
                    Helpers.ColourOutfitPart(renderer, __instance, ee, outfitPart, newOutfitObject.name);
                }
            }
        }
        [HarmonyPatch(nameof(Character.UpdateColorizedOutfitRamps)), HarmonyPostfix]
        private static void UpdateColorizedOutfitRamps(Character __instance, EquipmentEntity ee) {
            var uid = Helpers.GetUIdFromCharacter(__instance);
            if (uid == null) {
                return;
            }
            List<Material>? mats = null;
            if (EntityPartStorage.perSave.RampOverrideByName.TryGetValue(uid, out var overrides)) {
                mats = Helpers.GetMats(__instance, ee);
                var eeName = ee.name ?? ee.ToString();
                if (eeName == null) {
#if DEBUG
                    Log.Log(new System.Diagnostics.StackTrace().ToString());
#endif
                    return;
                }
                if (overrides.TryGetValue(eeName, out var pair)) {
                    foreach (var mat in mats) {
                        if (ee.PrimaryRamps.Count > pair.PrimaryIndex && pair.PrimaryIndex >= 0) {
                            mat.SetTexture(ShaderProps._Ramp1, ee.PrimaryRamps[pair.PrimaryIndex]);
                        }
                        if (ee.SecondaryRamps.Count > pair.SecondaryIndex && pair.SecondaryIndex >= 0) {
                            mat.SetTexture(ShaderProps._Ramp2, ee.SecondaryRamps[pair.SecondaryIndex]);
                        }
                    }
                }
            }
            if (EntityPartStorage.perSave.CustomColorsByName.TryGetValue(uid, out var overrides2)) {
                mats = Helpers.GetMats(__instance, ee);
                var eeName = ee.name ?? ee.ToString();
                if (eeName == null) {
#if DEBUG
                    Log.Log(new System.Diagnostics.StackTrace().ToString());
#endif
                    return;
                }
                if (overrides2.TryGetValue(eeName, out var customColor)) {
                    foreach (var mat in mats) {
                        if (customColor.Item1 != null) {
                            mat.SetTexture(ShaderProps._Ramp1, customColor.Item1.MakeTex());
                        }
                        if (customColor.Item2 != null) {
                            mat.SetTexture(ShaderProps._Ramp2, customColor.Item2.MakeTex());
                        }
                    }
                }
            }
        }
        [HarmonyPatch(nameof(Character.MergeOverlays)), HarmonyPrefix]
        private static void MergeOverlays(Character __instance) {
            m_CurrentUid = Helpers.GetUIdFromCharacter(__instance);
            m_IsPreviewCharacter = LiveEEPreview.IsPreviewCharacter(__instance);
        }
        [HarmonyPatch(nameof(Character.OnRenderObject)), HarmonyPrefix]
        private static void OnRenderObject(Character __instance) {
            m_CurrentUid = Helpers.GetUIdFromCharacter(__instance);
            m_IsPreviewCharacter = LiveEEPreview.IsPreviewCharacter(__instance);
        }
    }

    [HarmonyPatch(typeof(Game))]
    private static class Game_Patch {
        [HarmonyPatch(nameof(Game.LoadGameForce)), HarmonyPrefix]
        private static void LoadGameForce() {
            m_IsCurrentlyLoadingGame = true;
        }

        [HarmonyPatch(nameof(Game.LoadArea), [typeof(BlueprintArea), typeof(BlueprintAreaEnterPoint), typeof(AutoSaveMode), typeof(SaveInfo), typeof(Action)]), HarmonyPrefix]
        private static void LoadArea() {
            EntityPartStorage.ClearCachedPerSave();
            if (m_IsCurrentlyLoadingGame) {
                m_CachedLinks.Clear();
                m_IsCurrentlyLoadingGame = false;
            }
        }
    }
    [HarmonyPatch(typeof(CharacterDollRoom), nameof(CharacterDollRoom.SetupUnit)), HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CharacterDollRoom_SetupUnit_Transpiler(IEnumerable<CodeInstruction> instructions) {
        bool first = true;
        var field = AccessTools.Field(typeof(CharacterDollRoom), nameof(CharacterDollRoom.m_Unit));
        foreach (var inst in instructions) {
            if (first && inst.LoadsField(field)) {
                first = false;
                yield return CodeInstruction.Call((CharacterDollRoom inst) => MaybeDollUnit(inst));
            } else {
                yield return inst;
            }
        }
    }
    private static BaseUnitEntity? MaybeDollUnit(CharacterDollRoom room) {
        if (EntityPartStorage.CharacterDollRoomNormalUnitHandling) {
            return room.m_Unit;
        } else {
            return null;
        }
    }
    // https://discord.com/channels/645948717400064030/791053285657542666/1430722763643158679
    // https://discord.com/channels/645948717400064030/791053285657542666/1430714113310330980
    [HarmonyPatch]
    private static class HandsEquipmentPatches {
        private static ConditionalWeakTable<UnitEntityView, UnitViewHandsEquipment> m_HaveToDispose = new();
        [HarmonyPatch(typeof(UnitViewHandsEquipment), MethodType.Constructor, [typeof(UnitEntityView), typeof(Character), typeof(bool), typeof(bool)]), HarmonyPostfix]
        private static void Ctor(UnitViewHandsEquipment __instance) {
            if (m_HaveToDispose.TryGetValue(__instance.View, out var equip)) {
                m_HaveToDispose.Remove(__instance.View);
                try {
                    DisposeAtHome(equip);
                } catch (Exception ex) {
                    Log.Log(ex.ToString());
                }
            }
            m_HaveToDispose.Add(__instance.View, __instance);
        }
        [HarmonyPatch(typeof(UnitEntityView), nameof(UnitEntityView.OnWillDetachFromData)), HarmonyPrefix]
        private static void Dispose(UnitEntityView __instance) {
            if (m_HaveToDispose.TryGetValue(__instance, out var equip)) {
                if (__instance.Data.View.HandsEquipment != equip) {
                    try {
                        DisposeAtHome(equip);
                    } catch (Exception ex) {
                        Log.Log(ex.ToString());
                    }
                }
            }
        }
        private static void DisposeAtHome(UnitViewHandsEquipment equip) {
            equip.Owner.UISettings.UnsubscribeFromBackpackVisibilityChange(new Action(equip.UpdateBackpackVisibility));
            equip.Owner.UISettings.UnsubscribeFromHelmetVisibilityChange(new Action(equip.UpdateHelmetVisibility));
            equip.Owner.UISettings.UnsubscribeFromHelmetVisibilityAboveAllChange(new Action(equip.UpdateHelmetVisibilityAboveAll));
            equip.Owner.UISettings.UnsubscribeFromGlovesVisibilityChange(new Action(equip.UpdateGlovesVisibility));
            equip.Owner.UISettings.UnsubscribeFromBootsVisibilityChange(new Action(equip.UpdateBootsVisibility));
            equip.Owner.UISettings.UnsubscribeFromArmorVisibilityChange(new Action(equip.UpdateArmorVisibility));
        }
    }
}

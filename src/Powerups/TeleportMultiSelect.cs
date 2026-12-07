using BoomerangFoo.UI;
using HarmonyLib;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace BoomerangFoo.Powerups
{
    // Teleport target selection among multiple thrown boomerangs. Shown under the Multi-Boomerang settings.
    public static class TeleportMultiSelect
    {
        public enum MultiSelectMode { Random, Directional, Closest, Farthest }

        public static MultiSelectMode MultiSelect = MultiSelectMode.Random;

        public static void GenerateUI(List<string> settingIds, string id, string attachAfter)
        {
            var multiSelect = Modifiers.CloneModifierSetting(id, "ModifierTeleportMultiSelect", "ui_label_edgeprotection", attachAfter);
            settingIds.Add(multiSelect.id);
            multiSelect.SetSliderOptions(
                ["ModifierTeleportMultiSelectRandom", "ModifierTeleportMultiSelectDirectional", "ModifierTeleportMultiSelectClosest", "ModifierTeleportMultiSelectFarthest"], 0,
                ["ModifierTeleportMultiSelectRandomHint", "ModifierTeleportMultiSelectDirectionalHint", "ModifierTeleportMultiSelectClosestHint", "ModifierTeleportMultiSelectFarthestHint"]);
            multiSelect.SetGameStartCallback((gameMode, sliderIndex) => {
                MultiSelect = (MultiSelectMode)sliderIndex;
            });
        }

        // Sort key: lower = preferred
        internal static float Score(Player player, Disc disc)
        {
            Vector2 toDisc = (Vector2)(disc.transform.position - player.transform.position);
            switch (MultiSelect)
            {
                case MultiSelectMode.Directional:
                    Vector2 facing = player.lastRotation.sqrMagnitude > 0f ? player.lastRotation.normalized : Vector2.up;
                    return Vector2.Angle(facing, toDisc);
                case MultiSelectMode.Closest:
                    return toDisc.sqrMagnitude;
                case MultiSelectMode.Farthest:
                    return -toDisc.sqrMagnitude;
                default:
                    return 0f;
            }
        }

        // Replaces the game's random starting index; 0 when the list was pre-sorted by preference
        internal static int StartIndex(int min, int max)
        {
            return MultiSelect == MultiSelectMode.Random ? Random.Range(min, max) : min;
        }
    }

    // Player.Teleport walks thrownDiscs starting at a random index and takes the first valid disc.
    // For non-random modes, sort the list by preference and start at index 0; restore the order afterwards.
    [HarmonyPatch(typeof(Player), nameof(Player.Teleport))]
    class PlayerTeleportMultiSelectPatch
    {
        static void Prefix(Player __instance, out List<Disc> __state)
        {
            __state = null;
            if (TeleportMultiSelect.MultiSelect == TeleportMultiSelect.MultiSelectMode.Random) return;
            var discs = __instance.thrownDiscs;
            if (discs == null || discs.Count < 2) return;
            __state = new List<Disc>(discs);
            var sorted = discs.Where(d => d != null).OrderBy(d => TeleportMultiSelect.Score(__instance, d)).ToList();
            sorted.AddRange(discs.Where(d => d == null));
            discs.Clear();
            discs.AddRange(sorted);
        }

        static void Postfix(Player __instance, List<Disc> __state)
        {
            if (__state == null) return;
            var discs = __instance.thrownDiscs;
            var remaining = new HashSet<Disc>(discs);
            var restored = __state.Where(remaining.Contains).ToList();
            restored.AddRange(discs.Where(d => !__state.Contains(d)));
            discs.Clear();
            discs.AddRange(restored);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var rangeInt = AccessTools.Method(typeof(Random), nameof(Random.Range), [typeof(int), typeof(int)]);
            var replacement = AccessTools.Method(typeof(TeleportMultiSelect), nameof(TeleportMultiSelect.StartIndex));
            bool replaced = false;
            foreach (var ins in instructions)
            {
                if (!replaced && ins.Calls(rangeInt))
                {
                    replaced = true;
                    yield return new CodeInstruction(OpCodes.Call, replacement).WithLabels(ins.labels);
                    continue;
                }
                yield return ins;
            }
            if (!replaced)
            {
                BoomerangFoo.Logger.LogWarning("Teleport multi-select: Random.Range not found in Player.Teleport; selection stays random");
            }
        }
    }
}

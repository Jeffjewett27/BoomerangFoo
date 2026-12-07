using BoomerangFoo.Settings;
using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BoomerangFoo.Patches
{
    [HarmonyPatch(typeof(UIMenuLobby), nameof(UIMenuLobby.GetClosestAvailableGridCell))]
    class UIMenuLobbyGetClosestAvailableGridCellPatch
    {
        static UICharacterGridCell.SelectionState[] selections;
        static void Prefix(UIMenuLobby __instance)
        {
            if (_CustomSettings.EnableDuplicatedCharacters)
            {
                if (selections == null || selections.Length < __instance.characterGridCells.Length)
                {
                    selections = new UICharacterGridCell.SelectionState[__instance.characterGridCells.Length];
                }
                for (int i = 0; i < __instance.characterGridCells.Length; i++)
                {
                    var cell = __instance.characterGridCells[i];
                    selections[i] = cell.selectionState;
                    cell.selectionState = UICharacterGridCell.SelectionState.Deselected;
                }
            }
        }

        static void Postfix(UIMenuLobby __instance)
        {
            if (_CustomSettings.EnableDuplicatedCharacters)
            {
                for (int i = 0; i < __instance.characterGridCells.Length; i++)
                {
                    var cell = __instance.characterGridCells[i];
                    cell.selectionState = selections[i];
                }
            }
        }
    }

    [HarmonyPatch(typeof(UIMenuLobby), "IsGridCellAvailable")]
    class UIMenuLobbyIsGridCellAvailablePatch
    {
        static bool Prefix(ref bool __result)
        {
            // if duplicated characters enabled, then don't block
            if (_CustomSettings.EnableDuplicatedCharacters)
            {
                __result = true;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(UIMenuLobby), nameof(UIMenuLobby.Init))]
    class UIMenuLobbyInitPatch
    {
        static void Postfix(UIMenuLobby __instance)
        {
            // Difficulty slider: Passive, Easy, Medium, Hard, Impossible (slider index = BotDifficulty + 1).
            // Init runs every time the lobby opens, so only rebuild the labels once.
            var slider = __instance.botDifficultySlider;
            int wanted = (int)SettingsManager.BotDifficulty.impossible + 2;
            if (slider.stringMap.Length != wanted)
            {
                var names = new I2.Loc.LocalizedString[wanted];
                names[0] = "Passive";
                for (int i = 0; i <= (int)SettingsManager.BotDifficulty.hard && i < slider.stringMap.Length; i++)
                {
                    names[i + 1] = slider.stringMap[i];
                }
                names[wanted - 1] = "Impossible";
                slider.stringMap = names;
            }
            slider.SetMaxValue(wanted - 1);
            BotPassive.SyncSlider(__instance);

            // Increase maximum number of bots
            // First change the slider
            int prevBots = __instance.numBotsSlider.maxValue;
            int numExtra = ModSettings.Instance.MaxPlayers - prevBots - 1;
            int prevLen = __instance.numBotsSlider.stringMap.Length;
            __instance.numBotsSlider.SetMaxValue(prevBots + numExtra);
            Array.Resize(ref __instance.numBotsSlider.stringMap, prevLen + numExtra);
            for (int i = prevLen; i < prevLen + numExtra; i++)
            {
                // 7-12 are fully supported; above that the lobby/HUD layouts get cramped
                __instance.numBotsSlider.stringMap[i] = i > 12 ? $"{i} (experimental)" : $"{i}";
            }
            
            // Next clone UILobbyPlayer objects
            prevLen = __instance.uiPlayers.Length;
            Array.Resize(ref __instance.uiPlayers, ModSettings.Instance.MaxPlayers);
            if (prevLen >= __instance.uiPlayers.Length) return;
            UILobbyPlayer lastPlayer = __instance.uiPlayers[prevLen - 1];
            Transform container = lastPlayer.transform.parent;

            for (int i = prevLen; i < __instance.uiPlayers.Length; i++)
            {
                // Real GameObject clone (MemberwiseClone shared the same native object, so every
                // extra bot drew into the last slot). Appended last so the layout group puts it on the right.
                GameObject clone = UnityEngine.Object.Instantiate(lastPlayer.gameObject, container, false);
                clone.name = $"{lastPlayer.gameObject.name} ({i})";
                clone.transform.SetAsLastSibling();
                UILobbyPlayer newPlayer = clone.GetComponent<UILobbyPlayer>();

                // Strip state copied from the template: spawned character model and the player icon
                // (SetupUIPlayer creates a fresh icon when its private reference is null).
                if (newPlayer.character != null)
                {
                    UnityEngine.Object.Destroy(newPlayer.character.gameObject);
                    newPlayer.character = null;
                }
                foreach (var icon in clone.GetComponentsInChildren<UIPlayerIcon>(true))
                {
                    UnityEngine.Object.Destroy(icon.gameObject);
                }

                __instance.uiPlayers[i] = newPlayer;
                newPlayer.SetupUIPlayer(i);
                newPlayer.readyState = UILobbyPlayer.ReadyState.Disabled;
                clone.SetActive(false);
                // Same initialization the original slots get from ResetAllPlayers: binds Rewired player i,
                // makes the slot a joinable human (Available) if that player has a controller, else hides it.
                try
                {
                    newPlayer.Reset();
                }
                catch (System.Exception e)
                {
                    BoomerangFoo.Logger.LogWarning($"Lobby slot {i} reset failed: {e.Message}");
                    newPlayer.playerType = PlayerType.Bot;
                    newPlayer.inputDevice = UILobbyPlayer.InputDevice.None;
                }
            }

        }
    }

    // Keeps the original layout for <= 6 players. Beyond that, takes over positioning of the lobby
    // player slots: 7-8 shrink to fit on one row, 9+ wrap into rows of 6 (shifted up a bit).
    [HarmonyPatch(typeof(UIMenuLobby), "Update")]
    class UIMenuLobbyUpdateLayoutPatch
    {
        const int OriginalSlots = 6;
        const int MaxSingleRow = 8;
        static float rowCenterY;
        static bool haveRowCenter;
        static Vector2 slotSize;

        static void Postfix(UIMenuLobby __instance)
        {
            var players = __instance.uiPlayers;
            if (players == null || players.Length <= OriginalSlots || players[0] == null) return;
            var container = players[0].transform.parent as RectTransform;
            var hlg = container != null ? container.GetComponent<HorizontalLayoutGroup>() : null;
            if (hlg == null) return;

            var active = new List<RectTransform>();
            foreach (var p in players)
            {
                if (p != null && p.gameObject.activeSelf && p.transform.parent == container)
                    active.Add((RectTransform)p.transform);
            }
            active.Sort((a, b) => a.GetSiblingIndex().CompareTo(b.GetSiblingIndex()));

            if (active.Count <= OriginalSlots)
            {
                if (!hlg.enabled)
                {
                    hlg.enabled = true;
                    foreach (var p in players) if (p != null) p.transform.localScale = Vector3.one;
                    LayoutRebuilder.MarkLayoutForRebuild(container);
                }
                else if (active.Count > 0)
                {
                    // Remember where the original layout puts the row so we can anchor to it later
                    var r = active[0];
                    rowCenterY = r.localPosition.y + CircleOffset(r).y;
                    haveRowCenter = true;
                    slotSize = r.rect.size;
                }
                return;
            }

            hlg.enabled = false;
            // Cloned slots were never sized by the layout group (they were inactive), so their rects
            // can be zero-sized, which hides the circle and shrinks the character to nothing.
            // Give every slot the size the original layout uses.
            Vector2 size = slotSize != Vector2.zero ? slotSize : ((RectTransform)players[0].transform).rect.size;
            foreach (var rt in active)
            {
                if (rt.rect.size != size)
                {
                    rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, size.x);
                    rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, size.y);
                    rt.GetComponent<UILobbyPlayer>().ScheduleLayoutUpdate();
                }
            }
            float w = size.x;
            // Use the circle (not the tall slot rect) for vertical spacing so extra rows stay in the visible area
            var circle0 = active[0].Find("Circle") as RectTransform;
            float h = circle0 != null ? circle0.rect.height * 1.05f : active[0].rect.height;
            float sp = hlg.spacing;
            float footprint = OriginalSlots * w + (OriginalSlots - 1) * sp;
            float centerX = container.rect.center.x;
            float centerY = haveRowCenter ? rowCenterY : container.rect.center.y;

            int n = active.Count;
            // Up to 8: one row. 9-12: rows of 6. Above 12: two rows of ceil(n/2).
            int cols = n <= MaxSingleRow ? n : (n <= 2 * OriginalSlots ? OriginalSlots : (n + 1) / 2);
            int rows = (n + cols - 1) / cols;
            // Multi-row grids keep the 8-across size until the rows themselves need to be wider
            int fitCount = n <= MaxSingleRow ? n : Mathf.Max(MaxSingleRow, cols);
            float scale = Mathf.Min(1f, footprint / (fitCount * w + (fitCount - 1) * sp));
            float stepX = (w + sp) * scale;
            float stepY = h * scale;
            // Center the block of rows on the original row, so extra rows push the top row up
            float topY = centerY + (rows - 1) * stepY / 2f;

            for (int i = 0; i < n; i++)
            {
                int row = i / cols;
                int col = i % cols;
                int inRow = Mathf.Min(cols, n - row * cols);
                float x = centerX + (col - (inRow - 1) / 2f) * stepX;
                float y = topY - row * stepY;
                var rt = active[i];
                rt.localScale = new Vector3(scale, scale, scale);
                // Position the rect's center (pivot-independent)
                Vector2 c = CircleOffset(rt) * scale;
                rt.localPosition = new Vector3(x - c.x, y - c.y, rt.localPosition.z);
            }
        }

        // Circle center relative to the slot's pivot, in the slot's (unscaled) local space
        static Vector2 CircleOffset(RectTransform slot)
        {
            var circle = slot.Find("Circle") as RectTransform;
            if (circle == null) return slot.rect.center;
            return (Vector2)circle.localPosition + circle.rect.center;
        }
    }

    // Slider index 0 is Passive; everything else maps to BotDifficulty (index - 1)
    [HarmonyPatch(typeof(UIMenuLobby), nameof(UIMenuLobby.OnChangeBotDifficultySlider))]
    class UIMenuLobbyOnChangeBotDifficultySliderPatch
    {
        static void Prefix(ref int value)
        {
            BotPassive.Enabled = value == 0;
            value = Math.Max(0, value - 1);
        }
    }

    [HarmonyPatch(typeof(UIMenuLobby), nameof(UIMenuLobby.UpdateBotSliders))]
    class UIMenuLobbyUpdateBotSlidersPatch
    {
        static void Postfix(UIMenuLobby __instance) => BotPassive.SyncSlider(__instance);
    }
}

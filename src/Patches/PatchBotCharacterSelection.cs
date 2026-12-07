using BoomerangFoo.Settings;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace BoomerangFoo.Patches
{
    // Bots pick characters without collisions: first an unused front-row character, then (once every
    // front-row character is taken) an unused back-row/alt character of a cell, and only after that
    // a random repeat.
    [HarmonyPatch(typeof(UILobbyPlayer), nameof(UILobbyPlayer.SetBot))]
    class UILobbyPlayerSetBotPatch
    {
        struct State
        {
            public UICharacterGridCell cell;
            public bool prevAlt;
        }

        static void Prefix(UILobbyPlayer __instance, ref UICharacterGridCell gridCell, out State __state)
        {
            __state = default;
            if (gridCell != null) return;
            var lobby = Singleton<UIManager>.Instance.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            if (lobby == null || lobby.characterGridCells == null) return;

            var used = new HashSet<CharacterType>();
            foreach (var p in lobby.uiPlayers)
            {
                if (p == null || p == __instance || p.character == null) continue;
                if (p.readyState == UILobbyPlayer.ReadyState.Selecting || p.readyState == UILobbyPlayer.ReadyState.Ready)
                    used.Add(p.character.characterType);
            }

            var gm = Singleton<GameManager>.Instance;
            var front = new List<UICharacterGridCell>();
            var back = new List<UICharacterGridCell>();
            var any = new List<(UICharacterGridCell, bool)>();
            foreach (var cell in lobby.characterGridCells)
            {
                if (cell == null) continue;
                var main = Traverse.Create(cell).Field<Character>("character").Value;
                if (main == null) continue;
                if (cell.lockState != UICharacterGridCell.LockState.Unlocked) continue;
                if (!_CustomSettings.EnableDuplicatedCharacters && cell.selectionState != UICharacterGridCell.SelectionState.Deselected) continue;

                bool altOk = cell.altCharacter != null && gm.IsCharacterUnlocked(cell.altCharacter.characterType);
                if (!used.Contains(main.characterType)) front.Add(cell);
                if (altOk && !used.Contains(cell.altCharacter.characterType)) back.Add(cell);
                any.Add((cell, false));
                if (altOk) any.Add((cell, true));
            }

            UICharacterGridCell chosen;
            bool useAlt;
            if (front.Count > 0) { chosen = front[Random.Range(0, front.Count)]; useAlt = false; }
            else if (back.Count > 0) { chosen = back[Random.Range(0, back.Count)]; useAlt = true; }
            else if (any.Count > 0) { (chosen, useAlt) = any[Random.Range(0, any.Count)]; }
            else return; // fall back to the game's own choice

            // SelectGridCell uses cell.currentCharacter, which depends on the cell's alt toggle.
            // Set it just for this selection and restore it afterwards.
            var alt = Traverse.Create(chosen).Field<bool>("altCharacterSelected");
            __state = new State { cell = chosen, prevAlt = alt.Value };
            alt.Value = useAlt;
            gridCell = chosen;
        }

        static void Postfix(State __state)
        {
            if (__state.cell != null)
            {
                Traverse.Create(__state.cell).Field<bool>("altCharacterSelected").Value = __state.prevAlt;
            }
        }
    }
}

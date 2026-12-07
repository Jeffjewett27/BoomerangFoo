using BoomerangFoo.Settings;
using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BoomerangFoo.Patches
{
    // Extends the Pick Teams grids (no team / team one / team two) from 6 cells to MaxPlayers,
    // When a grid holds more than 6, it keeps full-size cells and grows along one axis instead:
    // the no-team grid becomes 3 rows tall and widens, the team grids become 3 columns wide and extend down.
    static class TeamGridExtender
    {
        const int OriginalCells = 6;

        // Fixed rows (no team) / fixed columns (teams) once a grid holds more than OriginalCells.
        const int ExtendedGridSize = 3;

        class GridInfo
        {
            public Vector2 cellSize;
            public Vector2 spacing;
            public GridLayoutGroup.Constraint constraint;
            public int constraintCount;
            public int lastShown = -1;
        }

        static readonly Dictionary<GridLayoutGroup, GridInfo> grids = new Dictionary<GridLayoutGroup, GridInfo>();

        public static void EnsureCells(ref UICharacterGridCell[] cells)
        {
            int max = ModSettings.Instance.MaxPlayers;
            if (cells == null || cells.Length == 0 || cells.Length >= max) return;
            int prevLen = cells.Length;
            var template = cells[prevLen - 1];
            System.Array.Resize(ref cells, max);
            for (int i = prevLen; i < max; i++)
            {
                var clone = Object.Instantiate(template.gameObject, template.transform.parent, false);
                clone.name = $"{template.gameObject.name} ({i})";
                clone.transform.SetAsLastSibling();
                cells[i] = clone.GetComponent<UICharacterGridCell>();
                cells[i].Empty(false);
            }
            var grid = template.transform.parent.GetComponent<GridLayoutGroup>();
            if (grid == null)
            {
                BoomerangFoo.Logger.LogWarning($"Team grid parent {template.transform.parent.name} has no GridLayoutGroup");
            }
        }

        // Called after the game fills/empties a team's cells
        public static void Relayout(UICharacterGridCell[] cells, int memberCount, int team)
        {
            if (cells == null || cells.Length <= OriginalCells) return;
            var grid = cells[0].transform.parent.GetComponent<GridLayoutGroup>();

            int shown = Mathf.Clamp(memberCount, OriginalCells, cells.Length);
            for (int i = OriginalCells; i < cells.Length; i++)
            {
                // Team 0 already hides its own empty cells; for teams 1/2 hide extras beyond what's needed
                bool active = team == 0 ? i < memberCount : i < shown;
                if (cells[i].gameObject.activeSelf != active) cells[i].gameObject.SetActive(active);
            }
            if (grid == null) return;

            if (!grids.TryGetValue(grid, out var info))
            {
                info = new GridInfo
                {
                    cellSize = grid.cellSize,
                    spacing = grid.spacing,
                    constraint = grid.constraint,
                    constraintCount = grid.constraintCount,
                };
                grids[grid] = info;
            }

            if (shown == info.lastShown) return;
            info.lastShown = shown;

            grid.cellSize = info.cellSize;
            grid.spacing = info.spacing;
            if (shown <= OriginalCells)
            {
                grid.constraint = info.constraint;
                grid.constraintCount = info.constraintCount;
                return;
            }

            // Full-size cells; the no-team grid grows horizontally, the team grids grow downward.
            grid.constraint = team == 0 ? GridLayoutGroup.Constraint.FixedRowCount : GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = ExtendedGridSize;
        }
    }

    [HarmonyPatch(typeof(UIMatchSettingTeamsModule), nameof(UIMatchSettingTeamsModule.Enable))]
    class UIMatchSettingTeamsModuleEnablePatch
    {
        static void Prefix(UIMatchSettingTeamsModule __instance)
        {
            TeamGridExtender.EnsureCells(ref __instance.noTeamCharacterGridCells);
            TeamGridExtender.EnsureCells(ref __instance.teamOneCharacterGridCells);
            TeamGridExtender.EnsureCells(ref __instance.teamTwoCharacterGridCells);
        }
    }

    [HarmonyPatch(typeof(UIMatchSettingTeamsModule), "UpdateTeamGridCells")]
    class UIMatchSettingTeamsModuleUpdateTeamGridCellsPatch
    {
        static void Postfix(UIMatchSettingTeamsModule __instance, int team)
        {
            var t = Traverse.Create(__instance);
            List<UILobbyPlayer> members = t.Method("GetTeamMembers", team).GetValue<List<UILobbyPlayer>>();
            UICharacterGridCell[] cells = t.Method("GetTeamGridCells", team).GetValue<UICharacterGridCell[]>();
            if (members == null || cells == null) return;
            TeamGridExtender.Relayout(cells, members.Count, team);
        }
    }
}

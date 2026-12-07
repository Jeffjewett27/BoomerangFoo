using HarmonyLib;

namespace BoomerangFoo.Patches
{
    // Hat cycling relies on HatType.None (0) being the first entry of every character's unlockedHats.
    // Some saves lost it; then the current hat "None" is never found in the list, so the index lands
    // past the end, "next" jumps back to None and "previous" can't find a starting point either:
    // the character is stuck hatless forever. Re-insert None whenever hats are queried.
    static class HatListRepair
    {
        public static void Ensure(CharacterType characterType)
        {
            var items = Singleton<SettingsManager>.Instance?.UnlockedItems;
            if (items?.unlockedCharacterHats == null) return;
            foreach (var entry in items.unlockedCharacterHats)
            {
                if (entry.characterType != characterType) continue;
                Repair(entry);
                return;
            }
        }

        public static void RepairAll()
        {
            var items = Singleton<SettingsManager>.Instance?.UnlockedItems;
            if (items?.unlockedCharacterHats == null) return;
            foreach (var entry in items.unlockedCharacterHats) Repair(entry);
        }

        static void Repair(UnlockedCharacterHats entry)
        {
            if (entry.unlockedHats == null) entry.unlockedHats = new System.Collections.Generic.List<int>();
            int idx = entry.unlockedHats.IndexOf((int)HatType.None);
            if (idx != 0)
            {
                if (idx > 0) entry.unlockedHats.RemoveAt(idx);
                entry.unlockedHats.Insert(0, (int)HatType.None);
            }
            if (!entry.unlockedHats.Contains((int)entry.lastSelectedHat))
            {
                entry.lastSelectedHat = HatType.None;
            }
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.UnlockDLCItems))]
    class GameManagerUnlockDLCItemsHatPatch
    {
        static void Postfix() => HatListRepair.RepairAll();
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.GetUnlockedHatIndex))]
    class GameManagerGetUnlockedHatIndexPatch
    {
        static void Prefix(CharacterType characterType) => HatListRepair.Ensure(characterType);
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.GetLastSelectedHatForCharacter))]
    class GameManagerGetLastSelectedHatPatch
    {
        static void Prefix(CharacterType characterType) => HatListRepair.Ensure(characterType);
    }
}

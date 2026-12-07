using HarmonyLib;
using I2.Loc;

namespace BoomerangFoo.Patches
{
    // With XInput off, the game blanks human player labels (text = " ") because Raw Input devices have no
    // physical player number. Lobby slot i is still bound to Rewired player i, so "P{i+1}" is accurate.
    [HarmonyPatch(typeof(UIPlayerIcon), nameof(UIPlayerIcon.SetPlayer))]
    class UIPlayerIconSetPlayerPatch
    {
        static void Postfix(UIPlayerIcon __instance, int playerID, PlayerType playerType)
        {
            if (playerType != PlayerType.Human || __instance.text == null) return;
            __instance.text.text = LocalizationManager.GetTranslation("ui_player_prefix") + (playerID + 1);
        }
    }
}

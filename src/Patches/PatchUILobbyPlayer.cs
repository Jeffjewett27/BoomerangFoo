using HarmonyLib;
using Rewired;

namespace BoomerangFoo.Patches
{
    [HarmonyPatch(typeof(UILobbyPlayer), nameof(UILobbyPlayer.AssignInputDevice))]
    class UILobbyPlayerAssignInputDevicePatch
    {
        static void Prefix(UILobbyPlayer __instance)
        {
            if (__instance.rewiredPlayer == null)
            {
                // Normally InputManagerBaseAwakePatch gives every slot its own Rewired player.
                // Fallback (e.g. expansion failed): share the last original player so this is never null.
                __instance.rewiredPlayer = ReInput.players.GetPlayer(__instance.playerID) ?? ReInput.players.GetPlayer(5);
            }
        }
    }
}

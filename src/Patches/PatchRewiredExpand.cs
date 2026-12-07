using System;
using BoomerangFoo.Settings;
using HarmonyLib;
using Rewired;

namespace BoomerangFoo.Patches
{
    // Rewired's player list is baked into the InputManager prefab (Player0..Player5 + System) and cannot grow
    // after initialization. Duplicate players in userData before InputManager_Base.Awake so every lobby slot
    // (slot i <-> Rewired player i) gets its own Rewired player and can be joined by its own controller.
    // Requires the Harmony patch to be applied before the first scene's InputManager wakes (plugin Awake does this).
    [HarmonyPatch(typeof(InputManager_Base), "Awake")]
    class InputManagerBaseAwakePatch
    {
        static void Prefix(InputManager_Base __instance)
        {
            try
            {
                var userData = __instance.userData;
                // playerCount includes the built-in System player
                int wanted = ModSettings.Instance.MaxPlayers + 1;
                int before = userData.playerCount;
                // Clone the last gameplay player so the copies inherit its maps/categories/assignment settings
                while (userData.playerCount < wanted && userData.playerCount > 1)
                {
                    userData.DuplicatePlayer(userData.playerCount - 1);
                }
                BoomerangFoo.Logger.LogInfo($"Rewired userData players: {before} -> {userData.playerCount}");
            }
            catch (Exception e)
            {
                BoomerangFoo.Logger.LogError("Rewired player expansion failed: " + e);
            }
        }
    }
}

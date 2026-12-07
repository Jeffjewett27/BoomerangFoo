using BoomerangFoo.Powerups;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFoo.Patches
{
    // Detects "dashed into and knocked back": inside Actor.CollisionEnter2D, when the other player is dashing,
    // the game calls StartPushback on this actor with a stun duration. Remember who we're colliding with,
    // then react to that stunned pushback.
    [HarmonyPatch(typeof(Actor), nameof(Actor.CollisionEnter2D))]
    class ActorCollisionEnter2DPatch
    {
        internal static Actor currentVictim;
        internal static Player currentOther;

        static void Prefix(Actor __instance, Collider2D collider, out (Actor, Player) __state)
        {
            __state = (currentVictim, currentOther);
            currentVictim = __instance;
            currentOther = collider != null ? collider.GetComponent<Player>() : null;
        }

        static void Postfix((Actor, Player) __state)
        {
            (currentVictim, currentOther) = __state;
        }
    }

    [HarmonyPatch(typeof(Actor), nameof(Actor.StartPushback))]
    class ActorStartPushbackPatch
    {
        static void Prefix(Actor __instance, float stunDuration)
        {
            var dasher = ActorCollisionEnter2DPatch.currentOther;
            if (stunDuration <= 0f || dasher == null || !dasher.IsDashing) return;
            if (__instance != ActorCollisionEnter2DPatch.currentVictim) return;
            if (__instance is Player victim)
            {
                BamboozlePowerup.OnDashKnockback(victim, dasher);
            }
        }
    }
}

namespace BoomerangFoo.Patches
{
    // Terminal mode keeps the ReverseInputs flag (timer, spreading, face) but not the flipped controls.
    // Hide the flag while the game flips player movement, and while bots pre-compensate for the flip.
    [HarmonyPatch(typeof(Player), "CalculateWalk")]
    class PlayerCalculateWalkTerminalPatch
    {
        static void Prefix(Player __instance, out bool __state) => __state = TerminalInputs.Hide(__instance);
        static void Postfix(Player __instance, bool __state) => TerminalInputs.Restore(__instance, __state);
    }

    [HarmonyPatch(typeof(PlayerAI), "PushControllerTowardsNextWaypoint")]
    class PlayerAIPushControllerTerminalPatch
    {
        static void Prefix(PlayerAI __instance, out (Player, bool) __state)
        {
            var player = Traverse.Create(__instance).Field<Player>("player").Value;
            __state = (player, player != null && TerminalInputs.Hide(player));
        }
        static void Postfix((Player, bool) __state) => TerminalInputs.Restore(__state.Item1, __state.Item2);
    }

    static class TerminalInputs
    {
        public static bool Hide(Player player)
        {
            if (BamboozlePowerup.FlipsInputs || !player.activePowerup.HasPowerup(PowerupType.ReverseInputs)) return false;
            player.activePowerup &= ~PowerupType.ReverseInputs;
            return true;
        }

        public static void Restore(Player player, bool hidden)
        {
            if (hidden && player != null) player.activePowerup |= PowerupType.ReverseInputs;
        }
    }
}

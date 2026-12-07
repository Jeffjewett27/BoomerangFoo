using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using BoomerangFoo.Patches;
using BoomerangFoo.UI;

namespace BoomerangFoo.Powerups
{
    public class BamboozlePowerup : CustomPowerup
    {
        public static bool DefaultImmunity = false;
        public static float DefaultDuration = 6f;

        private static BamboozlePowerup instance;
        public static BamboozlePowerup Instance { get
            {
                instance ??= new BamboozlePowerup();
                return instance;
            } 
        }

        private static readonly FieldInfo isPowerupTimerOn = typeof(Player).GetField("isPowerupTimerOn", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo powerupTimer = typeof(Player).GetField("powerupTimer", BindingFlags.NonPublic | BindingFlags.Instance);

        public enum CollideEffectMode { None, Pass, Contagious, Cursed, Terminal }

        // Cursed and Terminal: hot potato, die when the timer runs out
        public static bool IsDeadly => Instance.CollideEffect == CollideEffectMode.Cursed || Instance.CollideEffect == CollideEffectMode.Terminal;
        // Terminal is the death timer without the flipped controls
        public static bool FlipsInputs => Instance.CollideEffect != CollideEffectMode.Terminal;

        public bool Immunity;
        public float Duration;
        public CollideEffectMode CollideEffect = CollideEffectMode.None;

        private static readonly UnityEngine.Color TerminalClockColor = new(0.9f, 0.15f, 0.15f, 1f);
        private static UnityEngine.Color? originalClockColor;

        // A freshly infected player can't spread it right back during the same collision
        private const float InfectionCooldown = 0.5f;
        private static readonly Dictionary<Player, float> lastInfectedTime = new();
        private static readonly MethodInfo startReverseInputsTimer = typeof(Player).GetMethod("StartReverseInputsTimer", BindingFlags.NonPublic | BindingFlags.Instance);

        protected BamboozlePowerup()
        {
            Name = "Bamboozled";
            LocalizationTerm = "powerup_reverseinputs";
            Immunity = DefaultImmunity;
            Duration = DefaultDuration;
        }
        public override void Activate()
        {
            base.Activate();
            PatchPlayer.OnPreInit += PlayerInit;
        }

        public override void Deactivate()
        {
            base.Deactivate();
            PatchPlayer.OnPreInit -= PlayerInit;
        }

        public override void GenerateUI()
        {
            if (hasGeneratedUI) return;
            base.GenerateUI();

            // duration
            var duration = Modifiers.CloneModifierSetting($"customPowerup.{Name}.duration", "ModifierBamboozleDuration", "ui_label_edgeprotection", $"customPowerup.{Name}.header");
            SettingIds.Add(duration.id);

            float[] durationValues = [1f, 2f, 3f, 4f, 6f, 9f, 12f, 15f, 20f, 30f, 45f, 60f, float.MaxValue / 2];
            string[] options = new string[durationValues.Length];
            string[] hints = new string[options.Length];
            options[options.Length - 1] = "ModifierInfinite";
            hints[options.Length - 1] = "ModifierBamboozleDurationHintInfinite";
            for (int i = 0; i < options.Length-1; i++)
            {
                options[i] = durationValues[i].ToString();
                hints[i] = $"ModifierBamboozleDurationHint__{options[i]}";
            }
            duration.SetSliderOptions(options, 4, hints);
            duration.SetGameStartCallback((gameMode, sliderIndex) => {
                BamboozlePowerup.Instance.Duration = durationValues[sliderIndex];
            });

            // invulnerable
            // collide effect
            var collide = Modifiers.CloneModifierSetting($"customPowerup.{Name}.collideEffect", "ModifierBamboozleCollide", "ui_label_edgeprotection", $"customPowerup.{Name}.duration");
            SettingIds.Add(collide.id);
            collide.SetSliderOptions(
                ["ModifierBamboozleCollideNone", "ModifierBamboozleCollidePass", "ModifierBamboozleCollideContagious", "ModifierBamboozleCollideCursed", "ModifierBamboozleCollideTerminal"], 0,
                ["ModifierBamboozleCollideNoneHint", "ModifierBamboozleCollidePassHint", "ModifierBamboozleCollideContagiousHint", "ModifierBamboozleCollideCursedHint", "ModifierBamboozleCollideTerminalHint"]);
            collide.SetGameStartCallback((gameMode, sliderIndex) => {
                BamboozlePowerup.Instance.CollideEffect = (CollideEffectMode)sliderIndex;
                lastInfectedTime.Clear();   // new match: drop players from earlier rounds
            });

            //var invulnerable = Modifiers.CloneModifierSetting($"customPowerup.{Name}.invulnerable", "Invulnerability", "Warm up round", $"customPowerup.{Name}.duration");
            //SettingIds.Add(invulnerable.id);
            //invulnerable.SetSliderOptions(["Off", "On"], 0, ["", "Cannot die while bamboozled"]);
            //invulnerable.SetSliderCallback((sliderIndex) => {
            //    BamboozlePowerup.Instance.Immunity = (sliderIndex == 1);
            //});
        }

        private void PlayerInit(Player player)
        {
            PlayerState playerState = CommonFunctions.GetPlayerState(player);
            playerState.reverseInputsDuration = Duration;
            playerState.reverseInputsImmunity = Immunity;
        }

        public static float StartReverseInputs(Player player)
        {
            PlayerState playerState = CommonFunctions.GetPlayerState(player);

            if (playerState.reverseInputsImmunity)
            {
                player.IsInvulnerable = true;
            }

            // Red timer in Cursed/Terminal modes (it kills you when it runs out)
            var clock = player.transform.Find("UITimer/Time")?.GetComponent<UnityEngine.UI.Image>();
            if (clock != null)
            {
                if (!originalClockColor.HasValue) originalClockColor = clock.color;
                clock.color = IsDeadly ? TerminalClockColor : originalClockColor.Value;
            }

            float duration = playerState.reverseInputsDuration;
            return duration;
        }

        public static void StopReverseInputs(Player player)
        {
            // Cursed/Terminal: still bamboozled when the timer reaches zero -> die
            if (IsDeadly
                && player.activePowerup.HasPowerup(PowerupType.ReverseInputs)
                && (bool)isPowerupTimerOn.GetValue(player)
                && (float)powerupTimer.GetValue(player) <= 0
                && player.actorState == Actor.ActorState.Alive)
            {
                player.IsInvulnerable = false;
                player.Die(Actor.DeathType.explosion);
            }

            if ((bool)isPowerupTimerOn.GetValue(player))
            {
                if ((float)powerupTimer.GetValue(player) <= 0)
                {
                    player.IsInvulnerable = false;
                }
            }
        }
    
        // Called when `victim` is knocked back by `dasher` dashing into them
        public static void OnDashKnockback(Player victim, Player dasher)
        {
            var mode = Instance.CollideEffect;
            if (mode == CollideEffectMode.None || victim == null || dasher == null || victim == dasher) return;
            if (!dasher.activePowerup.HasPowerup(PowerupType.ReverseInputs)) return;
            if (victim.actorState == Actor.ActorState.Dead) return;
            float now = UnityEngine.Time.time;
            if (lastInfectedTime.TryGetValue(dasher, out float t) && now - t < InfectionCooldown) return;

            lastInfectedTime[victim] = now;
            startReverseInputsTimer.Invoke(victim, [0f]); // duration is replaced by the StartReverseInputsTimer patch

            if (mode == CollideEffectMode.Pass || IsDeadly)
            {
                // Remove it from the dasher without the timer "running out" (which would kill in Terminal).
                // With the timer off, RunReverseInputsTimer hides the UI on the next frame.
                dasher.activePowerup &= ~PowerupType.ReverseInputs;
                isPowerupTimerOn.SetValue(dasher, false);
                powerupTimer.SetValue(dasher, 0f);
                if (dasher.IsInvulnerable && CommonFunctions.GetPlayerState(dasher).reverseInputsImmunity) dasher.IsInvulnerable = false;
            }
        }
    }
}

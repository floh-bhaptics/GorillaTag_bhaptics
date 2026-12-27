using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using GorillaLocomotion;
using GorillaLocomotion.Gameplay;
using TagEffects;

using MyBhapticsTactsuit;


namespace GorillaTag_bhaptics
{
    [BepInPlugin("org.bepinex.plugins.GorillaTag_bhaptics", "Gorilla Tag bhaptics integration", "3.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public static TactsuitVR tactsuitVr;
#pragma warning disable CS0109 // Remove unnecessary warning
        internal static new ManualLogSource Log;
#pragma warning restore CS0109

        // All patterns the mod plays. Used to warn about patterns missing in the bHaptics portal project.
        public static readonly string[] AllPatterns =
        {
            "heartbeat", "colorchange", "movement_l", "movement_r", "zipline", "knockback", "launched",
            "touch", "highfive_l", "highfive_r", "fistbump_l", "fistbump_r"
        };

        private static ConfigEntry<bool> debugLog;
        public static bool DebugLog { get { return debugLog != null && debugLog.Value; } }

        // Only written if DebugLog is switched on in BepInEx/config/org.bepinex.plugins.GorillaTag_bhaptics.cfg
        public static void LogDebug(string text)
        {
            if (DebugLog) Log.LogMessage("[Debug] " + text);
        }

        private void Awake()
        {
            // Make my own logger so it can be accessed from the Tactsuit class
            Log = base.Logger;
            // Plugin startup logic
            Logger.LogMessage("Plugin GorillaTag_bhaptics is loaded!");
            debugLog = Config.Bind("Debug", "DebugLog", false,
                "Write every played pattern, touch and other useful details to BepInEx/LogOutput.log. Restart the game after changing this.");
            LogDebug("Debug log is on. Game version " + Application.version);
            tactsuitVr = new TactsuitVR();
            // one startup heartbeat so you know the vest works correctly
            tactsuitVr.PlaybackHaptics("HeartBeat");
            // patch all functions
            var harmony = new Harmony("bhaptics.patch.gorillatag");
            // patch each hook on its own, so one renamed game function can't take the others down with it
            TryPatch(harmony, typeof(bhaptics_UpdateColor));
            TryPatch(harmony, typeof(bhaptics_ApplyStatusEffect));
            TryPatch(harmony, typeof(bhaptics_HandTap));
            TryPatch(harmony, typeof(bhaptics_Zipline));
            TryPatch(harmony, typeof(bhaptics_Knockback));
            TryPatch(harmony, typeof(bhaptics_ClampedKnockback));
            TryPatch(harmony, typeof(bhaptics_Launch));
            TryPatch(harmony, typeof(bhaptics_Touch));
            TryPatch(harmony, typeof(bhaptics_HighFive));
        }

        // Run an effect without ever letting an exception escape into the game's own code
        private static void Safely(Action effect)
        {
            try { effect(); }
            catch (Exception e) { Log.LogError("Effect failed: " + e); }
        }

        // direction is relative to the player's body: x is right, z is forward.
        // bhaptics patterns start in the front, then rotate to the left. 0 is front, 90 is left, 270 is right.
        private static float GetAngle(Vector3 localDirection)
        {
            float angle = Mathf.Atan2(-localDirection.x, localDirection.z) * Mathf.Rad2Deg;
            return angle < 0f ? angle + 360f : angle;
        }

        private static void TryPatch(Harmony harmony, Type patchClass)
        {
            try
            {
                harmony.CreateClassProcessor(patchClass).Patch();
                LogDebug("Patched " + patchClass.Name);
            }
            catch (Exception e) { Log.LogError("Could not patch " + patchClass.Name + ": " + e); }
        }


        // The game also calls this with the unchanged color, e.g. when another player's skin cosmetic is switched off.
        // So only play the effect if your own color is really a different one than before.
        [HarmonyPatch(typeof(GorillaTagger), "UpdateColor", new Type[] { typeof(float), typeof(float), typeof(float) })]
        public class bhaptics_UpdateColor
        {
            private static Vector3? lastColor = null;

            [HarmonyPostfix]
            public static void Postfix(float red, float green, float blue)
            {
                Safely(() =>
                {
                    Vector3 color = new Vector3(red, green, blue);
                    // the first call only sets your saved color on startup
                    bool changed = lastColor.HasValue && (color - lastColor.Value).magnitude > 0.001f;
                    lastColor = color;
                    LogDebug("Color update, " + (changed ? "new color" : "nothing changed"));
                    if (changed) tactsuitVr.PlaybackHaptics("ColorChange");
                });
            }
        }

        [HarmonyPatch(typeof(GorillaTagger), "ApplyStatusEffect", new Type[] { typeof(GorillaTagger.StatusEffect), typeof(float) })]
        public class bhaptics_ApplyStatusEffect
        {
            [HarmonyPostfix]
            public static void Postfix(GorillaTagger.StatusEffect newStatus)
            {
                Safely(() =>
                {
                    LogDebug("Status effect: " + newStatus);
                    tactsuitVr.PlaybackHaptics("ColorChange");
                });
            }
        }

        // The game raises OnHandTap once when a hand of the local player lands on a surface,
        // not while it keeps holding on. Subscribe as soon as the player object exists.
        // The intensity follows the speed of the slap.
        [HarmonyPatch(typeof(GorillaTagger), "Awake")]
        public class bhaptics_HandTap
        {
            private const float MinIntensity = 0.3f;
            // hand speeds in m/s: MinIntensity up to SlowSlap, then ramping up to 100% at HardSlap
            private const float SlowSlap = 0.5f;
            private const float HardSlap = 5.0f;

            [HarmonyPostfix]
            public static void Postfix(GorillaTagger __instance)
            {
                if (GorillaTagger.Instance != __instance) return;
                __instance.OnHandTap -= OnHandTap;
                __instance.OnHandTap += OnHandTap;
            }

            private static void OnHandTap(bool isLeftHand, Vector3 position, Vector3 normal)
            {
                Safely(() =>
                {
                    float speed = GorillaTagger.Instance.handTapSpeed;
                    float ramp = Mathf.InverseLerp(SlowSlap, HardSlap, speed);
                    LogDebug("Hand tap " + (isLeftHand ? "left" : "right") + " at " + speed.ToString("F2") + " m/s");
                    tactsuitVr.Movement(!isLeftHand, Mathf.Lerp(MinIntensity, 1.0f, ramp));
                });
            }
        }

        // BeginClimbing is called for everything you can grab (ropes, ziplines, other players, ...)
        [HarmonyPatch(typeof(GTPlayer), "BeginClimbing")]
        public class bhaptics_Zipline
        {
            [HarmonyPostfix]
            public static void Postfix(GorillaZipline ___currentZipline)
            {
                Safely(() => { if (___currentZipline != null) tactsuitVr.PlaybackHaptics("zipline"); });
            }
        }

        [HarmonyPatch(typeof(GTPlayer), "ApplyKnockback")]
        public class bhaptics_Knockback
        {
            [HarmonyPostfix]
            public static void Postfix(GTPlayer __instance, Vector3 direction, float speed)
            {
                Safely(() => PlayKnockback(__instance, direction, speed));
            }

            public static void PlayKnockback(GTPlayer player, Vector3 direction, float speed)
            {
                // the game ignores anything slower as well
                if (speed <= 0.01f) return;
                LogDebug("Knockback at " + speed.ToString("F2") + " m/s");
                if (tactsuitVr.IsPlaying("knockback")) return;
                // you are pushed along direction, so the hit came from the opposite side
                Vector3 hitFrom = player.bodyCollider.transform.InverseTransformDirection(-direction);
                tactsuitVr.PlayBackHit("knockback", GetAngle(hitFrom), 0f);
            }
        }

        // same thing, used by some of the gadgets
        [HarmonyPatch(typeof(GTPlayer), "ApplyClampedKnockback")]
        public class bhaptics_ClampedKnockback
        {
            [HarmonyPostfix]
            public static void Postfix(GTPlayer __instance, Vector3 direction, float speed)
            {
                Safely(() => bhaptics_Knockback.PlayKnockback(__instance, direction, speed));
            }
        }

        [HarmonyPatch(typeof(GTPlayer), "DoLaunch")]
        public class bhaptics_Launch
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                Safely(() => tactsuitVr.PlaybackHaptics("launched"));
            }
        }

        // The game detects high fives and fist bumps itself and calls this once for each of the two hands
        [HarmonyPatch(typeof(HandEffectsTrigger), "PlayHandEffects")]
        public class bhaptics_HighFive
        {
            [HarmonyPostfix]
            public static void Postfix(HandEffectsTrigger __instance, TagEffectsLibrary.EffectType effectType, bool ___rightHand)
            {
                Safely(() =>
                {
                    // only the local player's own hand
                    if (__instance.Rig == null || !__instance.Rig.isOfflineVRRig) return;
                    string postfix = ___rightHand ? "_r" : "_l";
                    if (effectType == TagEffectsLibrary.EffectType.HIGH_FIVE) tactsuitVr.PlaybackHaptics("highfive" + postfix);
                    if (effectType == TagEffectsLibrary.EffectType.FIST_BUMP) tactsuitVr.PlaybackHaptics("fistbump" + postfix);
                });
            }
        }

        // The game has no event for being touched, so compare the hands of all other players
        // with the local player's body. Plays once per touch, until the hand has left again.
        [HarmonyPatch(typeof(GorillaTagger), "LateUpdate")]
        public class bhaptics_Touch
        {
            // How close (in m) a hand has to get to the body to touch it, and how far it has to leave.
            // Measured from the wrist to the game's body collider, which is thinner than the visible gorilla.
            private const float TouchDistance = 0.20f;
            private const float ReleaseDistance = 0.30f;
            private const float Cooldown = 0.25f;
            // for the debug log: hands within this distance (in m) are followed until they leave again
            private const float WatchDistance = 0.60f;

            private static readonly HashSet<Transform> touchingHands = new HashSet<Transform>();
            private static float nextTouch = 0f;
            private static bool failed = false;
            // only used for the debug log
            private static readonly Dictionary<Transform, float> closestApproach = new Dictionary<Transform, float>();
            private static int lastPlayerCount = -1;

            [HarmonyPostfix]
            public static void Postfix()
            {
                if (failed) return;
                // this runs every frame, so switch it off after an error instead of flooding the log
                try { CheckHands(); }
                catch (Exception e) { failed = true; Log.LogError("Touch effect disabled: " + e); }
            }

            private static void CheckHands()
            {
                GTPlayer player = GTPlayer.Instance;
                if (player == null || player.bodyCollider == null) return;
                IReadOnlyList<VRRig> rigs = VRRigCache.ActiveRigs;
                if (DebugLog && rigs.Count != lastPlayerCount)
                {
                    lastPlayerCount = rigs.Count;
                    CapsuleCollider body = player.bodyCollider;
                    LogDebug("Players including you: " + rigs.Count + ". Your body: radius " + body.radius.ToString("F2")
                        + ", height " + body.height.ToString("F2") + ", scale " + body.transform.lossyScale.y.ToString("F2"));
                }
                // only the local player is left, so nobody can be touching
                if (rigs.Count <= 1) { touchingHands.Clear(); return; }
                for (int i = 0; i < rigs.Count; i++)
                {
                    VRRig rig = rigs[i];
                    if (rig == null || rig.isLocal) continue;
                    CheckHand(player.bodyCollider, rig.leftHandTransform, rig.scaleFactor, i, "left");
                    CheckHand(player.bodyCollider, rig.rightHandTransform, rig.scaleFactor, i, "right");
                }
            }

            private static void CheckHand(CapsuleCollider body, Transform hand, float handScale, int player, string side)
            {
                if (hand == null) return;
                Vector3 local = body.transform.InverseTransformPoint(hand.position) - body.center;
                float distance = DistanceToBody(local, body.height, body.radius) * body.transform.lossyScale.y;
                if (DebugLog) WatchHand(hand, distance, player, side);

                if (distance > ReleaseDistance * handScale) { touchingHands.Remove(hand); return; }
                if (distance > TouchDistance * handScale) return;
                if (touchingHands.Contains(hand) || Time.time < nextTouch) return;
                touchingHands.Add(hand);
                nextTouch = Time.time + Cooldown;

                // not all the way to the edge, or a small pattern would be shifted off the vest
                float shift = Mathf.Clamp(local.y / body.height, -0.4f, 0.4f);
                LogDebug("Touched by the " + side + " hand of player " + player + ", distance " + distance.ToString("F2") + " m");
                tactsuitVr.PlayBackHit("touch", GetAngle(local), shift);
            }

            // Logs how close a hand came once it has left again, to find a good TouchDistance
            private static void WatchHand(Transform hand, float distance, int player, string side)
            {
                float closest;
                bool watched = closestApproach.TryGetValue(hand, out closest);
                if (distance <= WatchDistance)
                {
                    if (!watched || distance < closest) closestApproach[hand] = distance;
                }
                else if (watched)
                {
                    closestApproach.Remove(hand);
                    LogDebug("The " + side + " hand of player " + player + " was near you, closest distance " + closest.ToString("F2") + " m");
                }
            }

            // distance from a point to the surface of an upright capsule, negative if it is inside
            private static float DistanceToBody(Vector3 local, float height, float radius)
            {
                float halfCore = Mathf.Max(height * 0.5f - radius, 0f);
                local.y -= Mathf.Clamp(local.y, -halfCore, halfCore);
                return local.magnitude - radius;
            }
        }

    }
}
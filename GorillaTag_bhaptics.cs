using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using GorillaLocomotion;
using GorillaLocomotion.Gameplay;
using TagEffects;

using MyBhapticsTactsuit;


namespace GorillaTag_bhaptics
{
    [BepInPlugin("org.bepinex.plugins.GorillaTag_bhaptics", "Gorilla Tag bhaptics integration", "3.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public static TactsuitVR tactsuitVr;
#pragma warning disable CS0109 // Remove unnecessary warning
        internal static new ManualLogSource Log;
#pragma warning restore CS0109

        private void Awake()
        {
            // Make my own logger so it can be accessed from the Tactsuit class
            Log = base.Logger;
            // Plugin startup logic
            Logger.LogMessage("Plugin GorillaTag_bhaptics is loaded!");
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
            try { harmony.CreateClassProcessor(patchClass).Patch(); }
            catch (Exception e) { Log.LogError("Could not patch " + patchClass.Name + ": " + e); }
        }


        [HarmonyPatch(typeof(GorillaTagger), "UpdateColor", new Type[] { typeof(float), typeof(float), typeof(float) })]
        public class bhaptics_UpdateColor
        {
            [HarmonyPostfix]
            public static void Postfix(GorillaTagger __instance)
            {
                //tactsuitVr.LOG("UpdateColor: "); 
                tactsuitVr.PlaybackHaptics("ColorChange");
            }
        }

        [HarmonyPatch(typeof(GorillaTagger), "ApplyStatusEffect", new Type[] { typeof(GorillaTagger.StatusEffect), typeof(float) })]
        public class bhaptics_ApplyStatusEffect
        {
            [HarmonyPostfix]
            public static void Postfix(GorillaTagger __instance, GorillaTagger.StatusEffect newStatus, float duration)
            {
                //tactsuitVr.LOG("Status: " + newStatus.ToString() + " " + duration.ToString() + " " + __instance.myVRRig.playerName + " " + __instance.offlineVRRig.playerName);
                //tactsuitVr.LOG("Go on: " + __instance.myVRRig.isMyPlayer.ToString() + " ");
                //if (__instance.currentStatus == newStatus) return;
                tactsuitVr.PlaybackHaptics("ColorChange");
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
                    float ramp = Mathf.InverseLerp(SlowSlap, HardSlap, GorillaTagger.Instance.handTapSpeed);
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
            // how close (in m) a hand has to get to the body to touch it, and how far it has to leave
            private const float TouchDistance = 0.08f;
            private const float ReleaseDistance = 0.16f;
            private const float Cooldown = 0.25f;

            private static readonly HashSet<Transform> touchingHands = new HashSet<Transform>();
            private static float nextTouch = 0f;
            private static bool failed = false;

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
                // only the local player is left, so nobody can be touching
                if (rigs.Count <= 1) { touchingHands.Clear(); return; }
                for (int i = 0; i < rigs.Count; i++)
                {
                    VRRig rig = rigs[i];
                    if (rig == null || rig.isLocal) continue;
                    CheckHand(player.bodyCollider, rig.leftHandTransform, rig.scaleFactor);
                    CheckHand(player.bodyCollider, rig.rightHandTransform, rig.scaleFactor);
                }
            }

            private static void CheckHand(CapsuleCollider body, Transform hand, float handScale)
            {
                if (hand == null) return;
                Vector3 local = body.transform.InverseTransformPoint(hand.position) - body.center;
                float distance = DistanceToBody(local, body.height, body.radius) * body.transform.lossyScale.y;

                if (distance > ReleaseDistance * handScale) { touchingHands.Remove(hand); return; }
                if (distance > TouchDistance * handScale) return;
                if (!touchingHands.Add(hand)) return;
                if (Time.time < nextTouch) return;
                nextTouch = Time.time + Cooldown;

                float shift = Mathf.Clamp(local.y / body.height, -0.5f, 0.5f);
                tactsuitVr.PlayBackHit("touch", GetAngle(local), shift);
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
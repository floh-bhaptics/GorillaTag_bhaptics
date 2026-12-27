using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BepInEx;
using Bhaptics.SDK2;
using GorillaTag_bhaptics;

namespace MyBhapticsTactsuit
{
    public class TactsuitVR
    {
        /* A class that contains the basic functions for the bhaptics Tactsuit, like:
         * - A Heartbeat function that can be turned on/off
         * - A function to read in and register all .tact patterns in the bHaptics subfolder
         * - A logging hook to output to the Melonloader log
         * - 
         * */
        public bool suitDisabled = true;
        public bool systemInitialized = false;
        // Event to start and stop the heartbeat thread
        private static ManualResetEvent HeartBeat_mrse = new ManualResetEvent(false);

        public void HeartBeatFunc()
        {
            while (true)
            {
                // Check if reset event is active
                HeartBeat_mrse.WaitOne();
                BhapticsSDK2.Play("heartbeat");
                Thread.Sleep(600);
            }
        }

        public TactsuitVR()
        {
            LOG("Initializing suit");
            suitDisabled = false;
            var res = BhapticsSDK2.Initialize("GW1zb4c4SifeEgShaqXs", "fx8VHyYJyLWeonUaTXb2", "");

            if (res > 0)
            {
                Plugin.Log.LogError("Failed to do bhaptics initialization: " + BhapticsUtils.ErrorCodeToMessage(res) + " (" + res + ")");
            }
            LOG("Starting HeartBeat thread...");
            Thread HeartBeatThread = new Thread(HeartBeatFunc);
            HeartBeatThread.Start();
            // asks the bHaptics server, so don't let the game wait for it
            Thread CheckThread = new Thread(CheckPatterns);
            CheckThread.IsBackground = true;
            CheckThread.Start();
        }

        // Compare the patterns the mod uses with the ones that are deployed in the bHaptics portal project
        private void CheckPatterns()
        {
            try
            {
                List<MappingMetaData> deployed = BhapticsSDK2.GetEventList();
                if (deployed.Count == 0)
                {
                    Plugin.Log.LogWarning("Could not get the list of patterns from the bHaptics portal.");
                }
                else
                {
                    List<string> names = deployed.Select(e => e.key).ToList();
                    Plugin.LogDebug("Patterns in the bHaptics portal project: " + string.Join(", ", names));
                    foreach (string pattern in Plugin.AllPatterns)
                    {
                        if (!names.Contains(pattern)) Plugin.Log.LogWarning("Pattern \"" + pattern + "\" is not in the deployed bHaptics portal project.");
                    }
                }

                if (!Plugin.DebugLog) return;
                // give the bHaptics Player some time to connect
                Thread.Sleep(5000);
                List<HapticDevice> devices = BhapticsSDK2.GetDevices();
                if (devices.Count == 0) Plugin.LogDebug("No bHaptics devices found. Is the bHaptics Player running?");
                foreach (HapticDevice device in devices)
                {
                    Plugin.LogDebug("Device: " + device.DeviceName + " (" + device.Position + "), connected: " + device.IsConnected);
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Checking the bHaptics patterns failed: " + e); }
        }

        public void LOG(string logStr)
        {
            Plugin.Log.LogMessage(logStr);
        }



        public void PlaybackHaptics(String key, float intensity = 1.0f, float duration = 1.0f, float xzAngle = 0f, float yShift = 0f)
        {
            int requestId = BhapticsSDK2.Play(key.ToLower(), intensity, duration, xzAngle, yShift);
            if (Plugin.DebugLog)
            {
                Plugin.LogDebug("Play \"" + key.ToLower() + "\", intensity " + intensity.ToString("F2") + ", angle " + xzAngle.ToString("F0")
                    + ", shift " + yShift.ToString("F2") + ", result " + requestId);
            }
        }

        public void PlayBackHit(String key, float xzAngle, float yShift)
        {
            // two parameters can be given to the pattern to move it on the vest:
            // 1. An angle in degrees [0, 360] to turn the pattern to the left
            // 2. A shift [-0.5, 0.5] in y-direction (up and down) to move it up or down
            PlaybackHaptics(key.ToLower(), 1f, 1f, xzAngle, yShift);
        }

        public void Movement(bool isRightHand, float intensity = 1.0f)
        {
            // one pattern per side, containing vest, arms and hands
            PlaybackHaptics(isRightHand ? "movement_r" : "movement_l", intensity);
        }


        public void StartHeartBeat()
        {
            HeartBeat_mrse.Set();
        }

        public void StopHeartBeat()
        {
            HeartBeat_mrse.Reset();
        }

        public bool IsPlaying(String effect)
        {
            return BhapticsSDK2.IsPlaying(effect.ToLower());
        }

        public void StopHapticFeedback(String effect)
        {
            BhapticsSDK2.Stop(effect.ToLower());
        }

        public void StopAllHapticFeedback()
        {
            StopThreads();
            BhapticsSDK2.StopAll();
        }

        public void StopThreads()
        {
            // Yes, looks silly here, but if you have several threads like this, this is
            // very useful when the player dies or starts a new level
            StopHeartBeat();
        }


    }
}
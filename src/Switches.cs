using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DG.Tweening;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// Floor buttons and the camera trips that show what they opened. The one who triggers it plays the game's own scene;
    /// the partner sees the button go down and the same trip, ending in the same opening animation.
    /// </summary>
    public static class Switches
    {
        private const float LongestTrip = 2.5f;
        private const float SceneTimeout = 12f;

        private static readonly Dictionary<ulong, Unlocker> buttons = new Dictionary<ulong, Unlocker>();
        // What a trip can show: locks and linked torches
        private static readonly Dictionary<ulong, MiniBehaviour> places = new Dictionary<ulong, MiniBehaviour>();
        private static readonly Dictionary<MiniBehaviour, float> shown = new Dictionary<MiniBehaviour, float>();
        private static bool showing;

        public static void AddButton(ulong id, Unlocker button) { buttons[id] = button; }

        public static void AddPlace(ulong id, MiniBehaviour place) { places[id] = place; }

        public static bool IsPressed(Unlocker button) { return (bool)Private.ButtonPressed.GetValue(button); }

        public static void OnPress(ulong id)
        {
            Unlocker button;
            if (!buttons.TryGetValue(id, out button) || button == null || IsPressed(button)) return;
            Private.ButtonPressed.SetValue(button, true);
            Private.UpdateButton.Invoke(button, null);
            if (button.gameObject.activeInHierarchy) Fx.UnlockerActivated(button, (KeyUse)Private.ButtonKey.GetValue(button));
            CheckGroup(button);
        }

        /// <summary>
        /// Several buttons (or torches) that open one thing, the last two pressed at once by different players: neither
        /// machine saw the group complete on its own press. The host opens it if nothing else has.
        /// </summary>
        public static void CheckGroup(MiniBehaviour part)
        {
            if (!Coop.Instance.IsHost) return;
            Type type = part.GetType();
            var target = AccessTools.Field(type, "target").GetValue(part) as Lock;
            var button = part as Unlocker;
            var group = (Array)AccessTools.Field(type, button != null ? "group" : "torchGroup").GetValue(part);
            if (target == null || group == null || group.Length == 0) return;
            DOVirtual.DelayedCall(SceneTimeout, delegate
            {
                if (part == null || target.Unlocked || !group.Cast<MiniBehaviour>().All(p => button != null ? IsPressed((Unlocker)p) : ((UnlockerTorch)p).Activated)) return;
                AccessTools.Method(type, button != null ? "UnlockTarget" : "Unlock").Invoke(part, null);
            }).SetId("TweenIdToKillOnLoad");
        }

        // ---------------------------------------------------------------- what opens without leaving a flag

        private static readonly Dictionary<Lock, float> opened = new Dictionary<Lock, float>();
        private const float SameOpening = 5f;

        public static void OnOpen(ulong id)
        {
            MiniBehaviour place;
            float last;
            var target = places.TryGetValue(id, out place) ? place as Lock : null;
            if (target != null && !(opened.TryGetValue(target, out last) && Time.unscaledTime - last < SameOpening)) target.Unlock();
        }

        [HarmonyPatch]
        static class Opened
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(EncounterHidden), "Unlock");
                yield return AccessTools.Method(typeof(BridgeLocked), "Unlock");
            }

            static void Postfix(Lock __instance)
            {
                float last;
                bool again = opened.TryGetValue(__instance, out last) && Time.unscaledTime - last < SameOpening;
                opened[__instance] = Time.unscaledTime;
                if (again || !Coop.Sharing || WorldState.Get(__instance.name)) return;
                foreach (var pair in places)
                    if (pair.Value == __instance) { Coop.Instance.Send(true, Msg.Open, w => w.Write(pair.Key)); return; }
            }
        }

        public static void OnTrip(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            var data = new TravelingDataStru(Read(r), Read(r), Read(r), Read(r));
            float timeCoef = r.ReadSingle();
            MiniBehaviour place;
            float last;
            if (!places.TryGetValue(id, out place) || place == null) return;
            // Both saw the cause (the same enemy dying, say): this machine is already playing it.
            if (shown.TryGetValue(place, out last) && Time.unscaledTime - last < SceneTimeout) return;
            var target = place as Lock;
            if (!Coop.Sender.Here || !GameManager.InGame || PauseManager.IsPaused && !showing || EncounterClose.Current != null
                || Player.Instance.Destroyable.IsDestroyed || !Player.Instance.Active && !showing)
            {
                // These two keep no flag that would open them later.
                if (target is EncounterHidden || target is BridgeLocked) target.Unlock();
                return;
            }
            if (target != null) World.Postpone(target.name, SceneTimeout);
            float distance = Vector2.Distance(place.transform.position, CameraManager.Instance.transform.position);
            if (distance > 1f) data.SpeedCoef = Mathf.Min(data.SpeedCoef, LongestTrip * FxData.Traveling.Speed / distance);
            showing = true;
            CameraManager.Instance.Traveling(place.transform.position, data, delegate
            {
                if (target == null) return; // a torch lights up with its flag
                World.Forget(target.name);
                target.Unlock();
            }, timeCoef, true, delegate { showing = false; });
        }

        private static float Read(BinaryReader r) { return Mathf.Clamp(r.ReadSingle(), 0f, 60f); }

        public static void Reset() { showing = false; shown.Clear(); opened.Clear(); }

        [HarmonyPatch(typeof(Unlocker), "OnTriggerEnter2D")]
        static class Pressed
        {
            private static string before = "";

            static void Prefix(Unlocker __instance, out bool __state)
            {
                __state = IsPressed(__instance);
                before = Items.Current;
                // The key it takes is charged once, even if two players touch the door at the same time.
                if (Coop.Instance.Playing) Items.Current = "Key/" + __instance.name + (Vector2)__instance.transform.position;
            }

            static void Finalizer() { Items.Current = before; }

            static void Postfix(Unlocker __instance, bool __state)
            {
                if (!__state && IsPressed(__instance) && Coop.Instance.Playing) Items.NotePaid(Items.Current);
                if (__state || !IsPressed(__instance) || !Coop.Sharing) return;
                foreach (var pair in buttons)
                    if (pair.Value == __instance) { Coop.Instance.Send(true, Msg.Press, w => w.Write(pair.Key)); return; }
            }
        }

        [HarmonyPatch(typeof(CameraManager), "Traveling")]
        static class Trip
        {
            static void Prefix(Vector2 destination, TravelingDataStru data, float timeAtDestinationCoef)
            {
                if (!Coop.Instance.Playing) return;
                foreach (var pair in places)
                {
                    if (pair.Value == null || Vector2.Distance(pair.Value.transform.position, destination) > 0.01f) continue;
                    shown[pair.Value] = Time.unscaledTime;
                    if (!Coop.Sharing) return;
                    ulong id = pair.Key;
                    Coop.Instance.Send(true, Msg.Trip, w =>
                    {
                        w.Write(id);
                        w.Write(data.Delay);
                        w.Write(data.SpeedCoef);
                        w.Write(data.TimeAtDestination);
                        w.Write(data.Zoom);
                        w.Write(timeAtDestinationCoef);
                    });
                    return;
                }
            }
        }
    }
}

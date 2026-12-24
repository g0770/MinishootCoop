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
    /// Races against a spirit or against the clock (torches). Whoever starts one brings along everybody nearby, and as soon
    /// as one of them reaches the finish it is won for all.
    /// </summary>
    public static class Races
    {
        private const float Reach = 45f;
        private static readonly FieldInfo travels = AccessTools.Field(typeof(RaceManager), "travelingToTarget");
        private static readonly MethodInfo unlock = AccessTools.Method(typeof(RaceManager), "UnlockTargets");

        // Spirits
        private static readonly Dictionary<ulong, NpcTiny> spirits = new Dictionary<ulong, NpcTiny>();
        private static readonly FieldInfo won = AccessTools.Field(typeof(NpcTiny), "playerHasWon");
        private static readonly FieldInfo finish = AccessTools.Field(typeof(NpcTiny), "finishLine");
        private static readonly MethodInfo touch = AccessTools.Method(typeof(NpcTiny), "OnTriggerEnter2D");
        /// <summary>The spirit this player is racing, from the countdown to the end of the last scene.</summary>
        private static NpcTiny rival;
        private static bool onTrack, losing;

        private enum Event : byte { Started, Won }

        private static readonly Dictionary<ulong, RaceManager> races = new Dictionary<ulong, RaceManager>();

        public static void Add(ulong id, RaceManager race) { races[id] = race; }

        public static void Add(ulong id, NpcTiny spirit) { spirits[id] = spirit; }

        public static void Reset() { rival = null; }

        /// <summary>This player is racing that spirit: hiding it now would cut the scene that gives the controls back.</summary>
        public static bool Busy(GameObject go) { return rival != null && rival.gameObject == go && !Ghost.Down; }

        private static void Tell(MiniBehaviour race, Event what)
        {
            if (!Coop.Sharing) return;
            foreach (ulong id in races.Where(p => p.Value == race).Select(p => p.Key).Concat(spirits.Where(p => p.Value == race).Select(p => p.Key)))
            {
                Player p = Player.Instance;
                Vector2 pos = p.transform.position, speed = p.Rigid.velocity;
                float angle = p.transform.eulerAngles.z;
                Coop.Instance.Send(true, Msg.Race, w =>
                {
                    w.Write(id);
                    w.Write((byte)what);
                    w.Write(pos.x);
                    w.Write(pos.y);
                    w.Write(speed.x);
                    w.Write(speed.y);
                    w.Write(angle);
                });
                return;
            }
        }

        public static void OnMessage(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            var what = (Event)r.ReadByte();
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            var speed = new Vector2(r.ReadSingle(), r.ReadSingle());
            float angle = r.ReadSingle();
            NpcTiny spirit;
            if (spirits.TryGetValue(id, out spirit) && spirit != null)
            {
                if (what == Event.Won) Won(spirit);
                else Join(spirit, pos);
                return;
            }
            RaceManager race;
            if (!races.TryGetValue(id, out race) || race == null) return;
            if (what == Event.Won) Won(race);
            else if (!race.Running && !race.Completed) Join(race, pos, speed, angle);
        }

        private static bool CanJoin(Component race, Vector2 pos)
        {
            Player p = Player.Instance;
            return Coop.Sender.Here && GameManager.InGame && !PauseManager.IsPaused && p.Active && !p.Destroyable.IsDestroyed && !Ghost.Down
                && EncounterClose.Current == null && Vector2.Distance(p.transform.position, pos) <= Reach && World.IsIn(race, LocationManager.Current);
        }

        private static void Join(NpcTiny spirit, Vector2 pos)
        {
            if (rival != null || !spirit.gameObject.activeInHierarchy || !CanJoin(spirit, pos)) return;
            CameraManager.StopStick();
            Player.Instance.SetPos(pos, Vector2.up);
            touch.Invoke(spirit, new object[] { null });
            Menu.Notify(Coop.Sender.Name + " empezó la carrera: con que llegue uno, ganan todos");
        }

        private static void Won(NpcTiny spirit)
        {
            if (rival != spirit || losing || (bool)won.GetValue(spirit)) return;
            won.SetValue(spirit, true);
            Menu.Notify(Coop.Sender.Name + " ganó la carrera");
            if (!onTrack || Ghost.Down) return;
            // The same the game does on crossing the line: wait there for the spirit, whose arrival plays the scene.
            Transform line = ((Collider2D)finish.GetValue(spirit)).transform;
            Player.View.MoveTo(line.position, line.eulerAngles + new Vector3(0f, 0f, 90f), 1.5f, Ease.OutBack);
            Player.Instance.SetActive(false);
        }

        private static void Join(RaceManager race, Vector2 pos, Vector2 speed, float angle)
        {
            if (!CanJoin(race, pos)) return;
            Player p = Player.Instance;
            CameraManager.StopStick();
            p.SetPos(pos, Vector2.up);
            p.transform.eulerAngles = new Vector3(0f, 0f, angle);
            p.Rigid.velocity = speed;
            // The same thing the starting line does, now and not when this ship touches it
            foreach (RaceCheckpoint line in race.GetComponentsInChildren<RaceCheckpoint>())
                if (line.IsStartCheckpoint) line.SetState(true);
            Private.StartRace.Invoke(race, null);
            Menu.Notify(Coop.Sender.Name + " largó una carrera. ¡Prendé todas las antorchas!");
        }

        private static void Won(RaceManager race)
        {
            if (race.Completed) return; // both won at once
            // With a camera trip, that message opens it.
            if (!(bool)travels.GetValue(race)) DOVirtual.DelayedCall(1.8f, delegate { if (race != null) unlock.Invoke(race, null); });
            if (!race.Running) return;
            foreach (RaceCheckpoint torches in race.GetComponentsInChildren<RaceCheckpoint>()) torches.SetState(true);
            Private.StopRace.Invoke(race, new object[] { true });
            Menu.Notify(Coop.Sender.Name + " ganó la carrera");
        }

        // ---------------------------------------------------------------- spirits

        [HarmonyPatch(typeof(NpcTiny))]
        static class Spirit
        {
            [HarmonyPrefix, HarmonyPatch("OnTriggerEnter2D")]
            static bool Touched() { return !Ghost.Down; }

            [HarmonyPostfix, HarmonyPatch("StartRace")]
            static void Go() { onTrack = true; }

            [HarmonyPrefix, HarmonyPatch("MiniUpdate")]
            static void Before(bool ___playerHasWon, out bool __state) { __state = ___playerHasWon; }

            [HarmonyPostfix, HarmonyPatch("MiniUpdate")]
            static void After(NpcTiny __instance, bool ___playerHasWon, bool __state) { if (___playerHasWon && !__state) Tell(__instance, Event.Won); }

            [HarmonyPostfix, HarmonyPatch("Restore")]
            static void Over(NpcTiny __instance) { if (rival == __instance) rival = null; }

            [HarmonyPostfix, HarmonyPatch("EndRaceWon")]
            static void Freed(NpcTiny __instance) { if (rival == __instance) rival = null; }
        }

        [HarmonyPatch(typeof(NpcFx), "TinyNpcRaceStart")]
        static class SpiritStarts
        {
            static void Postfix(NpcTiny npc)
            {
                rival = npc;
                onTrack = losing = false;
                Tell(npc, Event.Started);
            }
        }

        [HarmonyPatch(typeof(NpcFx), "TinyNpcRaceLost")]
        static class SpiritWins { static void Postfix() { losing = true; } }

        // ---------------------------------------------------------------- torches

        [HarmonyPatch(typeof(RaceManager), "StartRace")]
        static class Started { static void Postfix(RaceManager __instance) { Tell(__instance, Event.Started); } }

        [HarmonyPatch(typeof(RaceManager), "StopRace")]
        static class Stopped { static void Postfix(RaceManager __instance, bool success) { if (success) Tell(__instance, Event.Won); } }
    }
}

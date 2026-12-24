using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>One-off scenes and mechanics that the game runs only for the player who triggers them.</summary>
    public static class Scenes
    {
        // Each player has to see these for themselves
        private static bool IsPersonal(string flag)
        {
            return flag == "CreditSeen" || flag.StartsWith("PrimordialDialogs") || flag.EndsWith("DialogSeen");
        }

        public static bool IsShared(string flag) { return !IsPersonal(flag); }

        private static T Get<T>(object from, string field) { return (T)AccessTools.Field(from.GetType(), field).GetValue(from); }

        /// <summary>The fall of the last dungeon. True when this machine plays it (and raises the flag) itself.</summary>
        public static bool Destruction()
        {
            Dungeon5Destruction scene = LocationManager.AllLocationsLoaded.Values.Where(l => l != null).SelectMany(l => World.All<Dungeon5Destruction>(l)).FirstOrDefault();
            if (scene == null) return false;
            if (WorldState.Get("FinalBossBeaten") && GameManager.InGame && Player.Instance.Active && !PauseManager.IsPaused && !Ghost.Down
                && EncounterClose.Current == null && World.IsIn(scene, LocationManager.Current))
            {
                AccessTools.Method(typeof(Dungeon5Destruction), "OnTriggerEnter2D").Invoke(scene, new object[] { null });
                return true;
            }
            WorldState.Set("Dungeon5Destroyed", true);
            Fx.Dungeon5EarthQuakeStop();
            World.Refresh(Get<GameObject>(scene, "BossDoorFinal"));
            World.Refresh(Get<GameObject>(scene, "FinalBridge"));
            Get<TransitionDungeonOutside>(scene, "dungeon5Transition").UpdateView();
            return true;
        }

        /// <summary>The true ending erases the save, which here belongs to several players.</summary>
        [HarmonyPatch(typeof(TrueEndingCutscene), "QuitAndErase")]
        static class KeepSave
        {
            static bool Prefix()
            {
                if (!Coop.Instance.HasSession) return true;
                Application.Quit();
                return false;
            }
        }

        /// <summary>This chase ends by lowering a flag, which are otherwise only shared when raised.</summary>
        [HarmonyPatch(typeof(NpcUnchosen), "FleeEnd")]
        static class ChaseEnded
        {
            static void Prefix(NpcUnchosen __instance, out bool __state) { __state = WorldState.Get(__instance.Id.Str()); }

            static void Postfix(NpcUnchosen __instance, bool __state)
            {
                string flag = __instance.Id.Str();
                if (__state && !WorldState.Get(flag) && Coop.Sharing) Coop.Instance.Send(true, Msg.WorldOff, w => w.Write(flag));
            }
        }

        /// <summary>Back to the arena lobby. Arriving with F9 leaves no door to go back to, and ghosts come back alive.</summary>
        [HarmonyPatch(typeof(ArenaManager), "SetPlayerBackToDoor")]
        static class ArenaExit
        {
            private static readonly MethodInfo setLast = AccessTools.PropertySetter(typeof(Transition), "LastTransition");

            static void Prefix(Transition[] ___transitions)
            {
                Ghost.Revive();
                if (Transition.LastTransition == null || !World.IsIn(Transition.LastTransition, LocationManager.Current)) setLast.Invoke(null, new object[] { ___transitions[0] });
            }
        }

        // ---------------------------------------------------------------- stuns

        [HarmonyPatch(typeof(StatusManager), "StunStart")]
        static class Stunned
        {
            static void Postfix(Enemy ___enemy, float duration)
            {
                World.NetEnemy net = World.Find(___enemy);
                if (net != null && Coop.Sharing) Coop.Instance.Send(true, Msg.Stun, w => { w.Write(net.Id); w.Write(duration); });
            }
        }

        public static void OnStun(BinaryReader r)
        {
            World.NetEnemy net = World.Find(r.ReadUInt64());
            float duration = r.ReadSingle();
            if (net != null && net.Enemy != null && net.Enemy.Active && !net.Enemy.Destroyable.IsDestroyed && duration > 0f && duration < 30f) net.Enemy.Status.StunStart(duration);
        }

        // ---------------------------------------------------------------- hidden encounters

        /// <summary>Somebody else woke up this ambush: its enemies are in our view, but switched off.</summary>
        public static void Ambush(EncounterHidden encounter)
        {
            if (Get<bool>(encounter, "isRunning")) return;
            encounter.gameObject.SetActive(true);
            Get<BoxCollider2D>(encounter, "coll").gameObject.SetActive(false);
            AccessTools.Field(typeof(EncounterHidden), "isRunning").SetValue(encounter, true);
            Get<EncounterWave>(encounter, "wave").Spawn();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    // -------------------------------------------------------------------- damage

    [HarmonyPatch(typeof(Destroyable), "GetDamaged")]
    static class DestroyableDamaged
    {
        static void Prefix(Destroyable __instance, Enemy ___enemy, ref float damage, out float __state)
        {
            __state = __instance.HpCurr;
            // Twice the health is half the damage: this way it can change in the middle of a game.
            if (___enemy != null && !World.ExactDamage) damage /= Coop.EnemyHealth;
        }

        static void Postfix(Destroyable __instance, Enemy ___enemy, float __state)
        {
            float lost = __state - __instance.HpCurr;
            if (lost <= 0f) return;
            World.NoteHit(__instance);
            // A lethal hit has already been reported as a kill.
            if (___enemy != null && Coop.Sharing) Score.Mine.Damage += lost;
            if (Coop.Sharing && !__instance.IsDestroyed) World.SendHit(__instance, lost);
        }
    }

    [HarmonyPatch(typeof(Destroyable), "GetDestroyed")]
    static class DestroyableDestroyed
    {
        static bool Prefix(Destroyable __instance, out bool __state)
        {
            __state = __instance.IsDestroyed;
            bool isPlayer = Player.Instance != null && __instance == Player.Instance.Destroyable;
            return !isPlayer || __instance.IsDestroyed || !Ghost.TryFall();
        }

        static void Postfix(Destroyable __instance, Enemy ___enemy, bool __state)
        {
            if (__state || !__instance.IsDestroyed) return;
            World.NoteHit(__instance);
            if (!Coop.Sharing) return;
            if (___enemy != null) Score.Mine.Kills++;
            World.SendKill(__instance);
        }
    }

    // -------------------------------------------------------------------- enemies

    /// <summary>A puppet's pattern advances when its owner says so. Owners count steps so the puppet can follow.</summary>
    [HarmonyPatch(typeof(AIPatternManager), "MiniUpdate")]
    static class PatternClock
    {
        static bool Prefix(Enemy ___enemy, float ___nextStepTime, out float __state)
        {
            __state = ___nextStepTime;
            return !World.IsPuppet(___enemy);
        }

        static void Postfix(Enemy ___enemy, float ___nextStepTime, float __state)
        {
            if (___nextStepTime == __state) return;
            World.NetEnemy net = World.Find(___enemy);
            if (net != null) net.Step++;
        }
    }

    /// <summary>Enemies go for whichever player is closer. Player.Position is swapped only while enemy code runs.</summary>
    static class Aim
    {
        private static int depth;
        private static Vector3 target;

        /// <summary>The player an enemy goes for, when it is not the local one; null when it is.</summary>
        public static Peer Rival(Vector3 from)
        {
            Peer p = Coop.Nearest(from, true);
            Player local = Player.Instance;
            if (p == null || Ghost.Down || local.Destroyable.IsDestroyed || !local.gameObject.activeInHierarchy) return p;
            return (p.Pos - (Vector2)from).sqrMagnitude < ((Vector2)(local.transform.position - from)).sqrMagnitude ? p : null;
        }

        public static bool PartnerIsCloser(Vector3 from) { return Rival(from) != null; }

        [HarmonyPatch(typeof(Player), "Position", MethodType.Getter)]
        static class PlayerPosition
        {
            static void Postfix(ref Vector3 __result) { if (depth > 0) __result = target; }
        }

        [HarmonyPatch(typeof(AIHelper), "AimPlayer")]
        static class AimPlayer
        {
            static bool Prefix(Transform t, ref Vector2 __result)
            {
                Peer rival = Rival(t.position);
                if (rival == null) return true;
                // A unit vector: a charging enemy multiplies its speed by it.
                __result = (rival.Pos - (Vector2)t.position).normalized;
                return false;
            }
        }

        [HarmonyPatch(typeof(AIHelper), "ToPlayer")]
        static class ToPlayer
        {
            static bool Prefix(Transform fromTransform, ref Vector2 __result)
            {
                Peer rival = Rival(fromTransform.position);
                if (rival == null) return true;
                __result = (rival.Pos - (Vector2)fromTransform.position).normalized;
                return false;
            }
        }

        [HarmonyPatch]
        static class EnemyMovement
        {
            static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(AIFollow), "MiniUpdate");
                yield return AccessTools.Method(typeof(AICharge), "MiniUpdate");
                yield return AccessTools.Method(typeof(AIBusher), "MiniUpdate");
            }

            static void Prefix(MonoBehaviour __instance, out bool __state)
            {
                Peer rival = Rival(__instance.transform.position);
                __state = rival != null;
                if (!__state) return;
                target = rival.Pos;
                depth++;
            }

            static void Finalizer(bool __state) { if (__state) depth--; }
        }
    }

    [HarmonyPatch(typeof(EncounterClose), "Begin")]
    static class EncounterBegun
    {
        // Current is not set when a ghost touched it: nothing started.
        static void Postfix(EncounterClose __instance) { if (Coop.Sharing && EncounterClose.Current == __instance) World.SendEncounter(__instance); }
    }

    // -------------------------------------------------------------------- shots

    [HarmonyPatch(typeof(BulletEmitter), "Fire")]
    static class EmitterFire
    {
        public static int Prefab = -1;
        static void Prefix(Bullet bulletPrefab) { Prefab = Coop.PartnerHere ? Coop.PrefabIndex(bulletPrefab) : -1; }
        static void Finalizer() { Prefab = -1; }
    }

    [HarmonyPatch(typeof(Bullet), "Launch")]
    static class BulletLaunched
    {
        static void Postfix(Bullet __instance, BulletData data)
        {
            if (EmitterFire.Prefab >= 0) Coop.Instance.RecordShot(EmitterFire.Prefab, __instance, data);
        }
    }

    [HarmonyPatch(typeof(Bomb), "Fire")]
    static class BombFired
    {
        static void Postfix(Vector2 pos, bool isLevelUp)
        {
            if (isLevelUp || !Coop.Sharing) return;
            Coop.Instance.Send(true, Msg.Bomb, w =>
            {
                w.Write((byte)PlayerStats.PowerBombLevel);
                w.Write(pos.x);
                w.Write(pos.y);
            });
        }
    }

    // -------------------------------------------------------------------- shared progress

    [HarmonyPatch(typeof(WorldState), "Set")]
    static class WorldFlag
    {
        private static readonly HashSet<string> achievements = new HashSet<string>(Enum.GetNames(typeof(Achievements)));

        static bool Prefix(string name, bool value, out bool __state)
        {
            __state = value && !WorldState.Get(name);
            return value || !World.Refreshing;
        }

        static void Postfix(string name, bool __state)
        {
            if (__state && Coop.Sharing && !achievements.Contains(name) && Scenes.IsShared(name)) Coop.Instance.Send(true, Msg.World, w => w.Write(name));
        }
    }

    [HarmonyPatch(typeof(PlayerState))]
    static class ProgressSetters
    {
        [HarmonyPostfix, HarmonyPatch("SetDungeonKeys")]
        static void Key(int increment) { Progress.Send(Progress.Kind.DungeonKey, LocationManager.DungeonIndex, increment); }

        [HarmonyPostfix, HarmonyPatch("SetDungeonBossKeys")]
        static void BossKey(int increment) { Progress.Send(Progress.Kind.BossKey, LocationManager.DungeonIndex, increment); }

        [HarmonyPostfix, HarmonyPatch("SetCurrency")]
        static void Money(Currency type, int increment)
        {
            if (type == Currency.SuperCrystal) Coins.Changed(increment);
            else Progress.Send(Progress.Kind.Currency, (int)type, increment);
        }

        [HarmonyPostfix, HarmonyPatch("SetModule")]
        static void Module(Modules item, bool value) { Progress.Send(Progress.Kind.Module, (int)item, value ? 1 : 0); }

        [HarmonyPostfix, HarmonyPatch("SetSkill")]
        static void NewSkill(Skill id, bool unlocked) { Progress.Send(Progress.Kind.Skill, (int)id, unlocked ? 1 : 0); }

        [HarmonyPostfix, HarmonyPatch("SetUniqueKey")]
        static void Unique(KeyUse id, bool owned) { Progress.Send(Progress.Kind.UniqueKey, (int)id, owned ? 1 : 0); }

        [HarmonyPostfix, HarmonyPatch("SetMap")]
        static void Map(MapRegion mapRegion, MapRegionState value)
        {
            if (value == MapRegionState.Unlocked) Progress.Send(Progress.Kind.Map, (int)mapRegion, (int)value);
        }

        [HarmonyPostfix, HarmonyPatch("SetStatsLevel")]
        static void Stat(Stats id, int increment)
        {
            // Upgrades bought with own points stay personal; the ones found in the world are for both.
            if (StatsCollected.Running) Progress.Send(Progress.Kind.StatPickup, (int)id, increment);
        }
    }

    [HarmonyPatch(typeof(StatsPickup), "Collect")]
    static class StatsCollected
    {
        public static bool Running;
        static void Prefix() { Running = true; }
        static void Finalizer() { Running = false; }
    }

    // -------------------------------------------------------------------- slow motion

    /// <summary>
    /// Hits slow time down on the machine that shows them only, which leaves it behind the partner's.
    /// The slow power and the big jumps keep theirs: they are how those moves work.
    /// </summary>
    [HarmonyPatch]
    static class HitSlowMotion
    {
        private static bool hit;

        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(FxDataStru), "PlayAllFx");
            yield return AccessTools.Method(typeof(PlayerView), "ModuleHeartCrystalProc");
        }

        static void Prefix() { hit = true; }
        static void Finalizer() { hit = false; }

        [HarmonyPatch(typeof(SGTime), "SlowInOut")]
        static class Slowing
        {
            static bool Prefix() { return !hit || !Coop.PartnerHere; }
        }
    }

    // -------------------------------------------------------------------- saves

    [HarmonyPatch(typeof(GameManager), "CheckSaveFile")]
    static class SaveLaunched
    {
        static void Prefix() { Coop.Instance.OnLaunchingSave(); }
    }

    /// <summary>The guest plays a copy of the host's save: it must not unlock the host's achievements on their account.</summary>
    [HarmonyPatch(typeof(SteamManager), "TryUnlockAchievement")]
    static class GuestAchievements
    {
        static bool Prefix() { return !Coop.OnGuestSave; }
    }
}

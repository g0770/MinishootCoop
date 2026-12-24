using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// One purse of crystals for everybody. The same enemy or jar drops its crystals on every machine, so each one counts once:
    /// taking it here takes it away from the others. The host's total is the good one.
    /// </summary>
    public static class Coins
    {
        private const float Interval = 1f;

        private class Loot { public ulong Id; public int Left; }

        // What each enemy or jar dropped here, and the crystals still lying around
        private static readonly Dictionary<ulong, Loot> loots = new Dictionary<ulong, Loot>();
        private static readonly Dictionary<Drop, Loot> lying = new Dictionary<Drop, Loot>();
        private static readonly Dictionary<Drop, ulong> flying = new Dictionary<Drop, ulong>();
        private static ulong dropping, collecting;
        // Changes this guest has told. The host counts them too: when it has heard them all, its total is up to date.
        private static int changes;
        private static float nextTotal;

        public static void Reset()
        {
            loots.Clear();
            lying.Clear();
            flying.Clear();
            changes = 0;
        }

        /// <summary>It died out of sight, so nothing was dropped here.</summary>
        public static void Forget(ulong id) { loots.Remove(id); }

        public static void Changed(int amount)
        {
            if (!Coop.Sharing || amount > 0 && collecting == 0) return;
            ulong loot = amount > 0 ? collecting : 0;
            string item = Items.Current;
            if (amount > 0) Score.Mine.Coins += amount;
            if (!Coop.Instance.IsHost) changes++;
            Coop.Instance.Send(true, Msg.Coins, w => { w.Write(loot); w.Write(amount); w.Write(item); });
        }

        public static void Receive(BinaryReader r)
        {
            ulong id = r.ReadUInt64();
            int amount = r.ReadInt32();
            string item = r.ReadString();
            Coop.Sender.PurseChanges++;
            Loot loot;
            if (id == 0)
            {
                if (!Items.FirstNews(item, amount)) return; // two bought it: already paid here
            }
            else if (loots.TryGetValue(id, out loot))
            {
                if (loot.Left <= 0) return; // both took the last one: already counted here
                loot.Left--;
                Drop drop = lying.Where(p => p.Value == loot).Select(p => p.Key).FirstOrDefault();
                if (drop != null)
                {
                    lying.Remove(drop);
                    if (drop.gameObject.activeSelf) drop.Recycle();
                }
            }
            PlayerState.SetCurrency(Currency.SuperCrystal, amount);
        }

        public static void Tick()
        {
            if (!Coop.Instance.IsHost || Time.unscaledTime < nextTotal || !GameManager.InGame) return;
            nextTotal = Time.unscaledTime + Interval;
            foreach (Peer p in Coop.Peers)
                if (p.Synced) Coop.Instance.SendTo(p, true, Msg.Purse, w => { w.Write(p.PurseChanges); w.Write(PlayerState.Currency[Currency.SuperCrystal]); });
        }

        public static void OnPurse(BinaryReader r)
        {
            int heard = r.ReadInt32(), total = r.ReadInt32();
            if (Coop.Sender.Id != 0 || heard != changes || !GameManager.InGame) return;
            int difference = total - PlayerState.Currency[Currency.SuperCrystal];
            if (difference != 0) PlayerState.SetCurrency(Currency.SuperCrystal, difference);
        }

        // ---------------------------------------------------------------- drops

        [HarmonyPatch(typeof(DropManager), "EnemyDrop")]
        static class EnemyDrops
        {
            static void Prefix(Enemy enemy) { dropping = World.IdOf(enemy.Destroyable); }
            static void Finalizer() { dropping = 0; }
        }

        [HarmonyPatch(typeof(Jar), "OnDestroyed")]
        static class JarDrops
        {
            static void Prefix(Jar __instance) { dropping = World.IdOf(__instance.Destroyable); }
            static void Finalizer() { dropping = 0; }
        }

        [HarmonyPatch(typeof(DropManager), "Pop")]
        static class NewLoot
        {
            static void Prefix(Drop.Type type, int nb)
            {
                if (type == Drop.Type.CrystalSuper && dropping != 0) loots[dropping] = new Loot { Id = dropping, Left = nb };
            }
        }

        [HarmonyPatch(typeof(Drop), "Pop")]
        static class Dropped
        {
            static void Prefix(Drop __instance, Drop.Type ___type)
            {
                if (___type != Drop.Type.CrystalSuper) return;
                lying.Remove(__instance); // they are reused
                flying.Remove(__instance);
                Loot loot;
                if (dropping != 0 && loots.TryGetValue(dropping, out loot)) lying[__instance] = loot;
            }
        }

        [HarmonyPatch(typeof(Drop), "Collect")]
        static class Taken
        {
            static void Prefix(Drop __instance)
            {
                Loot loot;
                if (!lying.TryGetValue(__instance, out loot)) return;
                lying.Remove(__instance);
                loot.Left--;
                flying[__instance] = loot.Id;
            }
        }

        [HarmonyPatch(typeof(Drop), "CollectEnd")]
        static class Counted
        {
            static void Prefix(Drop __instance)
            {
                if (flying.TryGetValue(__instance, out collecting)) flying.Remove(__instance);
            }

            static void Finalizer() { collecting = 0; }
        }
    }
}

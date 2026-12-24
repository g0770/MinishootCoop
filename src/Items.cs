using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// Items lying in the world or for sale. When one player takes one, the partner's copy plays the same scene and gives
    /// its reward there. Each machine rewards an item once: its own scene, or else the partner's Progress message.
    /// </summary>
    public static class Items
    {
        /// <summary>The item whose rewards (or price) are being applied, or "".</summary>
        public static string Current = "";

        // By name, the same key the game uses to save them
        private static readonly HashSet<string> collectedHere = new HashSet<string>();
        private static readonly HashSet<string> followed = new HashSet<string>();
        private static readonly HashSet<string> received = new HashSet<string>();
        // Who told us about each item: of two players who took it at once, only the first one counts
        private static readonly Dictionary<string, byte> tellers = new Dictionary<string, byte>();
        private static readonly MethodInfo setSticky = AccessTools.PropertySetter(typeof(CameraManager), "StickyPoint");
        private static Pickup watched;
        private static Transform stickyBefore;
        // The crystal that ends a dungeon also takes both players out of it, even if the partner has already left
        private static CrystalBoss exit;
        private static float exitUntil;

        public static bool CollectedHere(string name) { return collectedHere.Contains(name); }

        /// <summary>The partner took it first and this machine is showing their scene.</summary>
        public static bool Followed(string name) { return followed.Contains(name); }

        /// <summary>
        /// Whether what this item gives (or costs) still has to be applied here. Two players who took it at once both
        /// tell the rest about it.
        /// </summary>
        public static bool FirstNews(string name, int value)
        {
            if (name == "") return true;
            if (collectedHere.Contains(name)) return false;
            byte teller;
            if (!tellers.TryGetValue(name, out teller)) tellers[name] = teller = Coop.Sender.Id;
            if (teller != Coop.Sender.Id) return false;
            if (value > 0) received.Add(name);
            return true;
        }

        /// <summary>Paid for here: the same charge coming from another player is not to be repeated.</summary>
        public static void NotePaid(string name) { collectedHere.Add(name); }

        private static bool Taken(string name) { return collectedHere.Contains(name) || received.Contains(name); }

        public static void Reset()
        {
            collectedHere.Clear();
            followed.Clear();
            received.Clear();
            tellers.Clear();
            exit = null;
            StopWatching();
        }

        public static void OnPickup(BinaryReader r)
        {
            string name = r.ReadString();
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            Pickup item = World.Named(name).Select(go => go.GetComponent<Pickup>()).FirstOrDefault(p => p != null);
            if (item == null || Taken(name) || item.Owned) return;
            exit = item as CrystalBoss;
            if (exit != null) { exitUntil = Time.unscaledTime + 120f; Tick(); return; }
            // Without the scene, the rewards still come in the partner's Progress message.
            if (Coop.Sender.Here && CanWatch) Follow(item, pos);
        }

        private static bool CanWatch
        {
            get
            {
                return GameManager.InGame && !PauseManager.IsPaused && EncounterClose.Current == null && !Ghost.Down
                    && !Player.Instance.Destroyable.IsDestroyed && Player.Instance.Active;
            }
        }

        public static void Tick()
        {
            if (exit == null) return;
            if (Time.unscaledTime > exitUntil || Taken(exit.name)) { exit = null; return; }
            if (!CanWatch || !World.IsIn(exit, LocationManager.Current)) return;
            CrystalBoss item = exit;
            exit = null;
            Follow(item, item.transform.position);
        }

        private static void Follow(Pickup item, Vector2 pos)
        {
            string name = item.name;
            item.gameObject.SetActive(true); // far from here, the game switches things off
            if (!item.gameObject.activeInHierarchy) return;
            followed.Add(name);
            if (item.Buyable != null && item.Buyable.Owner != null) item.Buyable.Owner.Interaction.Hide(); // it was offering this
            var scarab = item as ScarabPickup;
            if (scarab != null) Private.Catch(scarab);
            item.transform.position = new Vector3(pos.x, pos.y, item.transform.position.z);
            watched = item;
            stickyBefore = CameraManager.Instance.StickyPoint;
            setSticky.Invoke(CameraManager.Instance, new object[] { null });
            CameraManager.Instance.Target = item.transform;
            item.Collect();
        }

        private static void StopWatching()
        {
            if (watched == null) return;
            watched = null;
            CameraManager.Instance.Target = Player.Instance.transform;
            if (stickyBefore != null) setSticky.Invoke(CameraManager.Instance, new object[] { stickyBefore });
        }

        private static IEnumerable<MethodBase> Overrides(string method)
        {
            return AccessTools.GetTypesFromAssembly(typeof(Pickup).Assembly).Where(t => typeof(Pickup).IsAssignableFrom(t))
                .Select(t => (MethodBase)t.GetMethod(method, AccessTools.all | BindingFlags.DeclaredOnly)).Where(m => m != null);
        }

        [HarmonyPatch]
        static class Collecting
        {
            private static bool running;

            static IEnumerable<MethodBase> TargetMethods() { return Overrides("Collect"); }

            static bool Prefix(Pickup __instance, out string __state)
            {
                __state = null;
                if (running) return true; // an override calling the base method
                string name = __instance.name;
                if (Coop.Instance.Playing)
                {
                    if (Taken(name)) return false;
                    collectedHere.Add(name);
                    Vector2 pos = __instance.transform.position;
                    if (Coop.Sharing) Score.Mine.Items++;
                    if (Coop.Sharing) Coop.Instance.Send(true, Msg.Pickup, w => { w.Write(name); w.Write(pos.x); w.Write(pos.y); });
                }
                __state = Current;
                Current = name;
                running = true;
                return true;
            }

            static void Finalizer(string __state)
            {
                if (__state == null) return;
                Current = __state;
                running = false;
            }
        }

        [HarmonyPatch]
        static class Collected
        {
            private static bool running;

            static IEnumerable<MethodBase> TargetMethods() { return Overrides("EndCollect"); }

            static void Prefix(Pickup __instance, out string __state)
            {
                __state = null;
                if (running) return;
                if (watched == __instance) StopWatching();
                __state = Current;
                Current = __instance.name;
                running = true;
            }

            static void Finalizer(string __state)
            {
                if (__state == null) return;
                Current = __state;
                running = false;
            }
        }

        /// <summary>The price belongs to the item, so two simultaneous purchases also pay once.</summary>
        [HarmonyPatch(typeof(NpcInteraction), "TryTrade")]
        static class Buying
        {
            static bool Prefix(NpcInteraction __instance, Buyable ___currentBuyable, ItemType ___itemType, Currency ___currency, out string __state)
            {
                __state = Current;
                if (!Coop.Instance.Playing) return true;
                if (___itemType == ItemType.LoreTablet)
                {
                    if (PlayerState.Currency[___currency] < 1) return true;
                    // No item here, only the price: this tablet costs one, whoever hands it over
                    Current = "LorePickupGiven" + WorldState.NextTabletIndexToGive;
                    collectedHere.Add(Current);
                    return true;
                }
                if (___currentBuyable == null) return true;
                if (Taken(___currentBuyable.name) || ___currentBuyable.Pickup.Owned)
                {
                    __instance.Hide(); // it comes back with the next item, if any
                    return false;
                }
                Current = ___currentBuyable.name;
                return true;
            }

            static void Finalizer(string __state) { Current = __state; }
        }
    }
}

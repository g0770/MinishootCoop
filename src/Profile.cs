using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// The guest's own progress: experience and skill tree. The guest plays a copy of the host's save, so this is
    /// kept inside that save, one entry per guest, and put back when they return.
    /// </summary>
    public static class Profile
    {
        private const float Interval = 1f;
        private const string Prefix = "CoopGuest_";
        private const int MaxLength = 400;

        /// <summary>Set by the menu from the config; used when Steam does not tell who this is.</summary>
        public static string LocalId = "";

        private static string sent;
        private static float nextCheck;
        private static int pointsToSpend = -1;

        private static string Id { get { return SteamManager.Initialized ? SteamUser.GetSteamID().ToString() : LocalId; } }

        // Upgrades bought with points. A power's first level is found in the world, so it belongs to both.
        private static int Bought(Stats id) { return Math.Max(0, PlayerState.StatsLevel[id] - PlayerHelper.GetStatsLowestLevel(id)); }

        private static void SetBought(Stats id, int bought)
        {
            int found = Math.Min(PlayerState.StatsLevel[id], PlayerHelper.GetStatsLowestLevel(id));
            PlayerState.StatsLevel[id] = Math.Min(found + bought, PlayerData.GetStatsData(id).LevelMax);
        }

        private static string Pack()
        {
            // The third number was their crystals, which are now shared: kept so that 0.4.0 trees still load.
            var values = new[] { PlayerState.XpTotal, PlayerState.StatsPoints, 0 }
                .Concat(PlayerHelper.StatsUIOrder.Select(id => Bought(id)));
            return string.Join(" ", values.Select(v => v.ToString()).ToArray());
        }

        private static bool Unpack(string text)
        {
            var values = new int[3 + PlayerHelper.StatsUIOrder.Length];
            string[] parts = text.Split(' ');
            if (parts.Length != values.Length) return false;
            for (int i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], out values[i]) || values[i] < 0) return false;
            PlayerState.XpTotal = values[0];
            PlayerState.StatsPoints = values[1];
            for (int i = 3; i < values.Length; i++) SetBought(PlayerHelper.StatsUIOrder[i - 3], values[i]);
            return true;
        }

        /// <summary>First time in this game: the host's level, with every point back to build a tree of their own.</summary>
        private static void StartFresh()
        {
            foreach (Stats id in PlayerHelper.StatsUIOrder)
                while (Bought(id) > 0)
                {
                    PlayerState.StatsLevel[id]--;
                    PlayerState.StatsPoints += PlayerData.GetStatsCost(id); // the cost of the level just removed
                }
            pointsToSpend = PlayerState.StatsPoints;
        }

        /// <summary>On the guest, once the game is running.</summary>
        public static void Started()
        {
            sent = null;
            if (pointsToSpend > 0) Menu.Notify("Tu árbol es propio: tenés " + pointsToSpend + " puntos para repartir");
            pointsToSpend = -1;
        }

        public static void Tick(bool now = false)
        {
            if (!now && Time.unscaledTime < nextCheck || !GameManager.InGame || !Coop.OnGuestSave) return;
            nextCheck = Time.unscaledTime + Interval;
            string text = Pack();
            if (text == sent) return;
            sent = text;
            Coop.Instance.Send(true, Msg.Profile, w => { w.Write(Id); w.Write(text); });
        }

        /// <summary>On the host.</summary>
        public static void Receive(BinaryReader r)
        {
            string id = r.ReadString(), text = r.ReadString();
            if (!Coop.Instance.IsHost || id == "" || id.Length > 64 || !id.All(char.IsLetterOrDigit) || text.Length > MaxLength) return;
            ES3.Save(Prefix + id, text, Private.SaveCache);
            SaveManager.SaveSlot(); // so that the game writes the file
        }

        /// <summary>Before anything in the loaded game has looked at these values.</summary>
        [HarmonyPatch(typeof(SaveManager), "LoadSlot")]
        static class GuestSaveLoaded
        {
            static void Postfix()
            {
                if (!Coop.OnGuestSave) return;
                string text = ES3.Load(Prefix + Id, SaveManager.CurrentFile, "");
                if (text == "" || !Unpack(text)) StartFresh();
            }
        }
    }
}

using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// The game gathers the whole save again with every coin, kill or switch, and in coop those of everybody arrive, often
    /// several in a frame. Here it is only noted, and gathered once when the file is about to be written. Writing it stops
    /// the picture for a moment, so the host does it less often, and a guest, whose copy of the game is thrown away, only
    /// when the game insists (bosses, upgrades, leaving).
    /// </summary>
    static class Saving
    {
        private static readonly System.Reflection.FieldInfo lastSave = AccessTools.Field(typeof(SaveManager), "lastSaveTime");
        private const float HostWait = 30f, GameWait = 5f;
        private static bool pending, gathering;

        [HarmonyPatch(typeof(SaveManager), "SaveSlot")]
        static class Gather
        {
            static bool Prefix(bool forceSave)
            {
                pending = !forceSave && !gathering && Coop.Instance != null && Coop.Instance.HasSession;
                return !pending;
            }
        }

        [HarmonyPatch(typeof(SaveManager), "StoreSaveFile")]
        static class Store
        {
            static void Prefix(bool force)
            {
                if (!pending) return;
                bool playing = Coop.Instance.HasSession;
                if (!force && (playing && !Coop.Instance.IsHost || Time.time - (float)lastSave.GetValue(null) <= (playing ? HostWait : GameWait))) return;
                Now();
            }
        }

        /// <summary>Another game is about to take the place of this one.</summary>
        [HarmonyPatch(typeof(SaveManager), "LoadSlot")]
        static class Load { static void Prefix() { pending = false; } }

        private static void Now()
        {
            pending = false;
            gathering = true;
            try { SaveManager.SaveSlot(); }
            finally { gathering = false; }
        }
    }
}

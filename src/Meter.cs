using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>Writes to the log now and then how smoothly the game runs, and how much of each frame is ours.</summary>
    [HarmonyPatch]
    static class Meter
    {
        private const float Interval = 30f;

        private static readonly Stopwatch watch = new Stopwatch();
        private static float started, worst, ours, ourWorst;
        private static int frames, slow;

        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Coop), "Update");
            yield return AccessTools.Method(typeof(Coop), "LateUpdate");
            yield return AccessTools.Method(typeof(Hud), "LateUpdate");
        }

        static void Prefix() { watch.Start(); }
        static void Finalizer() { watch.Stop(); }

        /// <summary>Once per frame.</summary>
        public static void Tick()
        {
            float mine = (float)watch.Elapsed.TotalMilliseconds, frame = Time.unscaledDeltaTime * 1000f;
            watch.Reset();
            if (!Coop.Instance.Playing || !GameManager.InGame) { started = 0f; return; }
            if (started == 0f)
            {
                started = Time.unscaledTime;
                worst = ours = ourWorst = 0f;
                frames = slow = 0;
                return;
            }
            frames++;
            if (frame > 40f) slow++;
            worst = Mathf.Max(worst, frame);
            ours += mine;
            ourWorst = Mathf.Max(ourWorst, mine);
            float seconds = Time.unscaledTime - started;
            if (seconds < Interval) return;
            Plugin.Log.LogInfo(string.Format("Rendimiento: {0:0} fps, peor cuadro {1:0} ms, {2} trabas; el mod {3:0.00} ms por cuadro, peor {4:0.0} ms; {5} jugadores, {6}, {7}x{8}, límite {9}, vsync {10}, {11} balas, {12} MB",
                frames / seconds, worst, slow, ours / frames, ourWorst, Coop.Peers.Count + 1, LocationManager.Current == null ? "" : LocationManager.Current.Id, Screen.width, Screen.height,
                Application.targetFrameRate, QualitySettings.vSyncCount, EmissionPools.BulletPools.Values.Sum(p => p.Active.Count), System.GC.GetTotalMemory(false) >> 20));
            started = 0f;
        }
    }
}

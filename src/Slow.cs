using System.IO;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// The slow power stops time for everybody nearby: whoever uses it starts it on the others' machines too, with its own
    /// strength and length, so that all of them see the same enemies at the same speed.
    /// </summary>
    public static class Slow
    {
        private const float Reach = 60f;

        /// <summary>The one running here was started by somebody else.</summary>
        private static bool remote;
        private static float power, seconds;

        public static void Reset() { if (remote) End(); }

        public static void Receive(BinaryReader r)
        {
            bool on = r.ReadBoolean();
            float scale = r.ReadSingle(), length = r.ReadSingle();
            Player p = Player.Instance;
            if (!on) { if (remote) End(); return; }
            if (Player.Powers.InSlowMo || !GameManager.InGame || !p.Active || !Coop.Sender.Here || Vector2.Distance(p.transform.position, Coop.Sender.Pos) > Reach
                || !(scale > 0.05f && scale < 1f) || !(length > 0f && length < 60f)) return;
            remote = true;
            power = scale;
            seconds = length;
            AccessTools.Field(typeof(PlayerPowers), "slowingDurationCnt").SetValue(Player.Powers, 0f);
            Player.View.PowerSlow();
            AccessTools.PropertySetter(typeof(PlayerPowers), "InSlowMo").Invoke(Player.Powers, new object[] { true });
        }

        private static void End()
        {
            if (Player.Instance != null && Player.Powers.InSlowMo && !(bool)AccessTools.Field(typeof(PlayerPowers), "endingSlowMo").GetValue(Player.Powers)) Player.Powers.EndSlowMo();
        }

        private static void Tell(bool on)
        {
            float scale = PlayerStatsDerived.SlowPower, length = PlayerStatsDerived.SlowDuration;
            if (Coop.Sharing) Coop.Instance.Send(true, Msg.Slow, w => { w.Write(on); w.Write(scale); w.Write(length); });
        }

        [HarmonyPatch(typeof(PlayerPowers), "UseSlow")]
        static class Used
        {
            static void Prefix(PlayerPowers __instance, out bool __state) { __state = __instance.InSlowMo; }
            static void Postfix(PlayerPowers __instance, bool __state) { if (!__state && __instance.InSlowMo) Tell(true); }
        }

        [HarmonyPatch(typeof(PlayerPowers), "EndSlowMo")]
        static class Ending { static void Postfix() { if (!remote) Tell(false); } }

        [HarmonyPatch(typeof(PlayerPowers), "OnEndSlowMoComplete")]
        static class Ended { static void Postfix() { remote = false; } }

        [HarmonyPatch(typeof(PlayerStatsDerived), "SlowPower", MethodType.Getter)]
        static class Power { static void Postfix(ref float __result) { if (remote) __result = power; } }

        [HarmonyPatch(typeof(PlayerStatsDerived), "SlowDuration", MethodType.Getter)]
        static class Length { static void Postfix(ref float __result) { if (remote) __result = seconds; } }
    }
}

using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>What each player did in this session. Everybody counts their own and tells the rest.</summary>
    public class Score
    {
        public string Name = "";
        public Color Color = Color.white;
        public float Damage;
        public int Kills, Falls, Revived, Coins, Items;

        private const float Interval = 3f;
        private const float ShowSeconds = 20f;

        public static Score Mine = new Score();
        private static readonly Dictionary<byte, Score> others = new Dictionary<byte, Score>();
        private static float started, ended, nextSend, showUntil;

        public static bool Visible { get { return Time.unscaledTime < showUntil; } }
        public static bool Any { get { return started > 0f; } }

        public static void Toggle() { showUntil = Visible ? 0f : Time.unscaledTime + ShowSeconds; }

        public static void Tick()
        {
            if (started == 0f || ended > 0f) { Mine = new Score(); others.Clear(); started = Time.unscaledTime; ended = 0f; }
            if (Time.unscaledTime < nextSend) return;
            nextSend = Time.unscaledTime + Interval;
            Score s = Mine;
            Coop.Instance.Send(true, Msg.Score, w =>
            {
                w.Write(s.Damage); w.Write(s.Kills); w.Write(s.Falls); w.Write(s.Revived); w.Write(s.Coins); w.Write(s.Items);
            });
        }

        public static void Receive(BinaryReader r)
        {
            Peer p = Coop.Sender;
            others[p.Id] = new Score
            {
                Name = p.Name, Color = p.Color, Damage = r.ReadSingle(), Kills = r.ReadInt32(), Falls = r.ReadInt32(),
                Revived = r.ReadInt32(), Coins = r.ReadInt32(), Items = r.ReadInt32()
            };
        }

        /// <summary>The session is over: the last word on the screen.</summary>
        public static void Finish()
        {
            if (started == 0f || ended > 0f) return;
            ended = Time.unscaledTime;
            if (ended - started > 60f) showUntil = ended + ShowSeconds;
        }

        public static string Length
        {
            get
            {
                int s = (int)((ended > 0f ? ended : Time.unscaledTime) - started);
                return s / 3600 > 0 ? s / 3600 + " h " + s / 60 % 60 + " min" : s / 60 + " min " + s % 60 + " s";
            }
        }

        public static List<Score> All()
        {
            Mine.Name = Coop.MyName == "" ? "Vos" : Coop.MyName;
            Mine.Color = Coop.MyColor;
            return new[] { Mine }.Concat(others.OrderBy(p => p.Key).Select(p => p.Value)).ToList();
        }
    }
}

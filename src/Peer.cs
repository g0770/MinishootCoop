using UnityEngine;

namespace MinishootCoop
{
    /// <summary>Another player in the session, as last reported by their machine. The host is always number 0.</summary>
    public class Peer
    {
        public static readonly string[] ColorNames = { "verde", "celeste", "naranja", "rosa", "rojo", "violeta", "amarillo", "blanco" };
        public static readonly Color[] Colors =
        {
            new Color(0.45f, 1f, 0.6f), new Color(0.45f, 0.8f, 1f), new Color(1f, 0.75f, 0.35f), new Color(1f, 0.55f, 0.85f),
            new Color(1f, 0.42f, 0.4f), new Color(0.72f, 0.58f, 1f), new Color(1f, 0.95f, 0.45f), Color.white
        };

        public readonly byte Id;
        /// <summary>Only the host is linked to everybody; a guest reaches the other guests through it.</summary>
        public readonly Link Link;
        public string Name = "Compañero";
        public bool HelloSent, Greeted, Synced;
        public float LastReceived = Time.unscaledTime;

        public string Location = "";
        public Vector2 Pos;
        /// <summary>Where they were last seen in the open, for the map.</summary>
        public Vector2? Outside;
        public bool Alive;
        public float Seen = -100f;
        public uint Tick;
        public readonly Clock Clock = new Clock();
        public readonly Avatar Ship;

        public int Hp, HpMax;
        /// <summary>The colour they chose.</summary>
        public byte Look;
        /// <summary>Their trail and hat; 0 is none.</summary>
        public byte Trail, Hat;

        public bool Down;
        public Vector2 DeathPos;
        /// <summary>Whom they are reviving, and for how long.</summary>
        public byte RevivingWho;
        public float Reviving;
        /// <summary>How long this machine's player has been reviving them.</summary>
        public float RevivedByMe;

        /// <summary>Purse changes heard from them.</summary>
        public int PurseChanges;

        public Peer(byte id, Link link)
        {
            Id = id;
            Link = link;
            Look = id;
            Ship = new Avatar(this);
        }

        public Color Color { get { return Colors[Look % Colors.Length]; } }

        /// <summary>Alive (or a ghost) and in the location we are looking at.</summary>
        public bool Here
        {
            get { return Alive && Time.unscaledTime - Seen < 2f && LocationManager.Current != null && Location == LocationManager.Current.Id; }
        }

        /// <summary>Able to revive somebody, now or when they finish loading.</summary>
        public bool Standing { get { return !Down && (Alive || Seen < 0f); } }
    }
}

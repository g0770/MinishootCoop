using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// Dying next to somebody leaves you as a ghost: you can move, but not shoot, touch or be hit. Any other player revives
    /// you by spending ReviveSeconds inside the zone where you died, or less among several. With nobody left standing, the ghost dies for real.
    /// </summary>
    public static class Ghost
    {
        public const float ReviveSeconds = 7f;
        private const float ReviveRadius = 3.5f;
        private const float SafeSecondsAfterRevive = 2f;
        public const float Alpha = 0.35f;

        /// <summary>The local player is a ghost.</summary>
        public static bool Down { get; private set; }
        public static Vector2 DeathPos { get; private set; }
        /// <summary>The one the local player is reviving, or null.</summary>
        public static Peer BeingRevived { get { return Coop.Peers.Where(p => p.RevivedByMe > 0f).OrderByDescending(p => p.RevivedByMe).FirstOrDefault(); } }

        private static bool dyingForReal;
        private static float safeUntil = -1f;
        private static readonly Dictionary<SpriteRenderer, float> alphas = new Dictionary<SpriteRenderer, float>();
        private static readonly List<Spot> spots = new List<Spot>();

        private static Destroyable Body { get { return Player.Instance.Destroyable; } }

        /// <summary>Called instead of the player's death. False lets the normal death happen.</summary>
        public static bool TryFall()
        {
            if (Down) return true;
            if (dyingForReal || !GameManager.InGame || !Coop.Peers.Any(p => p.Here && !p.Down)) return false;
            Down = true;
            Score.Mine.Falls++;
            DeathPos = Player.Position;
            // In mid air there may be a hole below: the zone goes where the game would bring the ship back.
            var safe = (List<Vector3>)Private.SafePos.GetValue(Player.Instance.SurfaceHandler);
            if ((Player.Instance.Movable.Dashing || Player.Instance.Movable.Jumping) && safe.Count > 0) DeathPos = safe[safe.Count - 1];
            Body.Invincible = true;
            safeUntil = -1f;
            foreach (SpriteRenderer sprite in Player.Instance.Sprites)
            {
                if (sprite == null) continue;
                alphas[sprite] = sprite.color.a;
            }
            return true;
        }

        public static void Revive()
        {
            if (!Down) return;
            Clear();
            Player.Instance.SetPos(DeathPos, Vector2.up, false);
            Private.HpCurr.Invoke(Body, new object[] { 0f });
            Body.RestorePartially(Mathf.Max(1, (Body.HpMax + 1) / 2));
            Body.Invincible = true;
            safeUntil = Time.time + SafeSecondsAfterRevive;
        }

        public static void DieForReal()
        {
            if (!Down) return;
            Clear();
            dyingForReal = true;
            try { Body.GetDestroyed(); }
            finally { dyingForReal = false; }
        }

        /// <summary>Back to a normal ship, without deciding whether it lives.</summary>
        public static void Clear()
        {
            foreach (Peer p in Coop.Peers) p.RevivedByMe = 0f;
            safeUntil = -1f;
            Watch(null);
            if (!Down) return;
            Down = false;
            foreach (var pair in alphas)
            {
                if (pair.Key == null) continue;
                Color c = pair.Key.color;
                c.a = pair.Value;
                pair.Key.color = c;
            }
            alphas.Clear();
            Body.Invincible = GameSettings.Invincibility;
            Player.Instance.ColliderHit.enabled = true;
        }

        public static void Tick()
        {
            if (!GameManager.InGame) return;
            if (safeUntil > 0f && Time.time > safeUntil)
            {
                safeUntil = -1f;
                Body.Invincible = GameSettings.Invincibility;
            }
            if (Down)
            {
                if (!Coop.Peers.Any(p => p.Standing)) { DieForReal(); return; }
                if (Progress(Coop.Me, 0f) >= 1f) { Revive(); return; }
                FollowWatched();
                Player.Instance.ColliderHit.enabled = false; // landing from a jump turns it back on
                foreach (var pair in alphas)
                {
                    if (pair.Key == null) continue;
                    Color c = pair.Key.color; // the colour itself belongs to Avatar.PaintOwn
                    c.a = pair.Value * Alpha;
                    pair.Key.color = c;
                }
            }
            foreach (Peer p in Coop.Peers)
            {
                bool inside = p.Down && !Down && p.Here && Player.Instance.Active && !Body.IsDestroyed
                    && Vector2.Distance(Player.Position, p.DeathPos) < ReviveRadius;
                // Stepping out loses progress little by little; anything else drops it.
                if (!p.Down)
                {
                    if (p.RevivedByMe > 0f && p.Here && Progress(p.Id, p.RevivedByMe) > 0.8f) Score.Mine.Revived++;
                    p.RevivedByMe = 0f;
                }
                else p.RevivedByMe = Mathf.Clamp(p.RevivedByMe + (inside ? SGTime.DeltaTime : -SGTime.DeltaTime), 0f, ReviveSeconds);
            }
        }

        // ---------------------------------------------------------------- watching the others meanwhile

        private static Transform eye;
        private static readonly System.Reflection.MethodInfo setSticky = AccessTools.PropertySetter(typeof(CameraManager), "StickyPoint");
        private static Transform stickyBefore;

        /// <summary>Whom the fallen is looking at, or null for themselves.</summary>
        public static Peer Watched { get; private set; }

        private static bool CanWatch(Peer p) { return p.Here && !p.Down; }

        /// <summary>The next one on this map, and after the last, our own ship.</summary>
        public static void WatchNext()
        {
            if (!Down || !Player.Instance.Active) return;
            var all = Coop.Peers.Where(CanWatch).OrderBy(p => p.Id).ToList();
            Watch(all.FirstOrDefault(p => Watched == null || p.Id > Watched.Id));
        }

        private static void Watch(Peer who)
        {
            CameraManager camera = CameraManager.Instance;
            if (who == null && Watched == null) return;
            if (who == null)
            {
                Watched = null;
                // Unless something else took the camera in the meantime
                if (camera != null && camera.Target == eye)
                {
                    camera.Target = Player.Instance.transform;
                    if (stickyBefore != null) setSticky.Invoke(camera, new object[] { stickyBefore });
                }
                return;
            }
            if (eye == null)
            {
                eye = new GameObject("CoopEye").transform;
                Object.DontDestroyOnLoad(eye.gameObject);
            }
            if (Watched == null)
            {
                stickyBefore = camera.StickyPoint;
                setSticky.Invoke(camera, new object[] { null });
            }
            Watched = who;
            eye.position = who.Pos;
            camera.Target = eye;
        }

        private static void FollowWatched()
        {
            if (Watched == null) return;
            // Moving our own ship brings the camera back to it
            if (!Coop.Peers.Contains(Watched) || !CanWatch(Watched) || PlayerInputs.Move.sqrMagnitude > 0.1f || CameraManager.Instance.Target != eye) Watch(null);
            else eye.position = Watched.Ship.Visible ? (Vector2)Watched.Ship.Position : Watched.Pos;
        }

        // ---------------------------------------------------------------- the circle where someone died

        /// <summary>How far those reviving this player (Me or another's number) have got, 0 to 1. Everybody's seconds add up.</summary>
        private static float Progress(byte who, float mine)
        {
            float total = mine;
            foreach (Peer p in Coop.Peers) if (p.Alive && p.RevivingWho == who && p.Id != who) total += p.Reviving;
            return Mathf.Clamp01(total / ReviveSeconds);
        }

        public static void DrawSpots(Transform parent)
        {
            int used = 0;
            if (GameManager.InGame && Coop.Instance.Playing)
            {
                if (Down) At(parent, used++).Draw(DeathPos, Progress(Coop.Me, 0f));
                foreach (Peer p in Coop.Peers)
                    if (p.Down && p.Here) At(parent, used++).Draw(p.DeathPos, Progress(p.Id, p.RevivedByMe));
            }
            for (; used < spots.Count; used++) spots[used].Hide();
        }

        private static Spot At(Transform parent, int index)
        {
            if (index == spots.Count) spots.Add(new Spot(parent));
            return spots[index];
        }

        private class Spot
        {
            private readonly LineRenderer ring, arc, fill;

            public Spot(Transform parent)
            {
                ring = NewLine(parent, new Color(0.6f, 1f, 0.7f, 0.35f), 0.08f);
                fill = NewLine(parent, new Color(0.6f, 1f, 0.7f, 0.12f), ReviveRadius); // a ring as wide as its radius is a disc
                arc = NewLine(parent, new Color(0.6f, 1f, 0.7f, 1f), 0.16f);
            }

            public void Hide() { ring.enabled = arc.enabled = fill.enabled = false; }

            public void Draw(Vector2 center, float progress)
            {
                ring.enabled = fill.enabled = true;
                arc.enabled = progress > 0f;
                SetArc(ring, center, 1f, ReviveRadius);
                SetArc(fill, center, 1f, ReviveRadius / 2f);
                if (arc.enabled) SetArc(arc, center, progress, ReviveRadius);
            }
        }

        private static LineRenderer NewLine(Transform parent, Color color, float width)
        {
            var go = new GameObject("CoopReviveRing");
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.material = new Material(Shader.Find("Sprites/Default"));
            line.startColor = line.endColor = color;
            line.widthMultiplier = width;
            line.useWorldSpace = true;
            line.sortingLayerName = SRSortingLayers.ShipsTop.name;
            return line;
        }

        private static void SetArc(LineRenderer line, Vector2 center, float amount, float radius)
        {
            const int segments = 48;
            int count = Mathf.Max(2, Mathf.CeilToInt(segments * amount) + 1);
            line.positionCount = count;
            for (int i = 0; i < count; i++)
            {
                float angle = Mathf.PI * (0.5f - 2f * amount * i / (count - 1));
                line.SetPosition(i, new Vector3(center.x + Mathf.Cos(angle) * radius, center.y + Mathf.Sin(angle) * radius, 0f));
            }
        }

        /// <summary>What to tell the player about the fallen, or null.</summary>
        public static string Hint(string giveUpKey)
        {
            if (Down)
            {
                float mine = Progress(Coop.Me, 0f);
                return mine > 0f ? "Te están reviviendo... " + Mathf.CeilToInt(ReviveSeconds * (1f - mine)) + " s"
                    : Watched != null ? "Mirando a " + Watched.Name + " (" + Menu.WatchKey + ": siguiente, moverte: volver a tu nave)"
                    : "Estás muerto. Te reviven si alguien pasa 7 s en la zona (" + (Coop.Peers.Any(CanWatch) ? Menu.WatchKey + ": mirar a los demás, " : "") + giveUpKey + ": reaparecer en el checkpoint)";
            }
            Peer fallen = BeingRevived ?? Coop.Peers.FirstOrDefault(p => p.Down && p.Here);
            if (fallen == null) return null;
            float progress = Progress(fallen.Id, fallen.RevivedByMe);
            return progress > 0f ? "Reviviendo a " + fallen.Name + "... " + Mathf.CeilToInt(ReviveSeconds * (1f - progress)) + " s"
                : "Quedate 7 s dentro de la zona para revivir a " + fallen.Name;
        }

        // ---------------------------------------------------------------- what a ghost cannot do

        [HarmonyPatch(typeof(PlayerWeapon), "Use")]
        static class NoShooting { static bool Prefix() { return !Down; } }

        [HarmonyPatch(typeof(PlayerPowers), "TryUse")]
        static class NoPowers
        {
            static bool Prefix(ref bool __result) { __result = false; return !Down; }
        }

        [HarmonyPatch(typeof(Transition), "OnTriggerEnter2D")]
        static class NoDoors { static bool Prefix() { return !Down; } }

        [HarmonyPatch(typeof(Pickup), "OnTriggerEnter2D")]
        static class NoPickups { static bool Prefix() { return !Down; } }

        [HarmonyPatch(typeof(Unlocker), "OnTriggerEnter2D")]
        static class NoSwitches { static bool Prefix() { return !Down; } }

        [HarmonyPatch(typeof(EncounterClose), "Begin")]
        static class NoEncounters { static bool Prefix() { return !Down; } }
    }
}

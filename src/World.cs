using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// Enemies, destructibles, encounters and world flags. Every machine simulates everything; for each enemy that both
    /// see, one machine is the owner and the others correct their copy (a "puppet") with the owner's snapshots.
    /// </summary>
    public static class World
    {
        private const int EnemyBytes = 27;
        private const float NearDistance = 40f;
        private const float EncounterPull = 30f;
        private const float PuppetTimeout = 1f;

        public class NetEnemy
        {
            public ulong Id;
            public Enemy Enemy;
            public string Location;
            /// <summary>Steps executed by the pattern; on a puppet, the last one seen from the owner.</summary>
            public byte Step;
            public byte RemoteStep;
            public bool Puppet;
            public float LastSnapshot = -100f;
            public float LastSent = -100f;
            public float LastHit = -100f;
            public float DiedAt = -100f;
            public readonly Track Track = new Track();
            /// <summary>Who moves it, while it is a puppet.</summary>
            public Peer Owner;
        }

        private static readonly Dictionary<ulong, Destroyable> destroyables = new Dictionary<ulong, Destroyable>();
        private static readonly Dictionary<Destroyable, ulong> destroyableIds = new Dictionary<Destroyable, ulong>();
        private static readonly Dictionary<ulong, NetEnemy> enemies = new Dictionary<ulong, NetEnemy>();
        private static readonly Dictionary<Enemy, NetEnemy> enemyLookup = new Dictionary<Enemy, NetEnemy>();
        private static readonly Dictionary<ulong, EncounterClose> encounters = new Dictionary<ulong, EncounterClose>();
        private static readonly Dictionary<string, List<GameObject>> named = new Dictionary<string, List<GameObject>>();
        private static readonly HashSet<string> indexed = new HashSet<string>();
        // Flags raised by the partner, and when to make their objects follow
        private static readonly Dictionary<string, float> toRefresh = new Dictionary<string, float>();
        // Bosses the partner has seen appear: until our own encounter is over, they must keep their long entrance here too
        private static readonly Dictionary<string, float> bossesSeen = new Dictionary<string, float>();
        // Encounter the partner started while this player could not join
        private static EncounterClose toJoin;
        private static Peer toJoinWith;
        private static float joinUntil;
        /// <summary>The damage being applied is what the partner measured, not a hit to scale.</summary>
        public static bool ExactDamage;

        /// <summary>While refreshing objects from the shared flags, their own "undo" corrections are ignored.</summary>
        public static bool Refreshing;

        // ---------------------------------------------------------------- identity

        /// <summary>
        /// Gives every object of newly loaded locations an id both machines agree on: location, name and initial
        /// position, before anything has moved.
        /// </summary>
        public static void Index()
        {
            foreach (Location location in LocationManager.AllLocationsLoaded.Values)
            {
                if (location == null || !indexed.Add(location.Id)) continue;
                var used = new HashSet<ulong>();
                foreach (Destroyable d in All<Destroyable>(location))
                {
                    ulong id = IdOf(location, d, used);
                    destroyables[id] = d;
                    destroyableIds[d] = id;
                    var enemy = d.GetComponent<Enemy>();
                    if (enemy == null) continue;
                    var net = new NetEnemy { Id = id, Enemy = enemy, Location = location.Id };
                    enemies[id] = net;
                    enemyLookup[enemy] = net;
                }
                foreach (EncounterClose e in All<EncounterClose>(location))
                    encounters[IdOf(location, e, used)] = e;
                foreach (RaceManager race in All<RaceManager>(location)) Races.Add(IdOf(location, race, used), race);
                foreach (NpcTiny spirit in All<NpcTiny>(location)) Races.Add(IdOf(location, spirit, used), spirit);
                foreach (Unlocker u in All<Unlocker>(location)) Switches.AddButton(IdOf(location, u, used), u);
                foreach (Lock l in All<Lock>(location)) Switches.AddPlace(IdOf(location, l, used), l);
                foreach (UnlockerTorch t in All<UnlockerTorch>(location)) Switches.AddPlace(IdOf(location, t, used), t);
                foreach (MiniBehaviour mb in All<MiniBehaviour>(location))
                {
                    List<GameObject> list;
                    if (!named.TryGetValue(mb.name, out list)) named[mb.name] = list = new List<GameObject>();
                    if (!list.Contains(mb.gameObject)) list.Add(mb.gameObject);
                }
                Plugin.Log.LogInfo("Indexado " + location.Id + ": " + used.Count + " objetos, " + enemies.Values.Count(e => e.Location == location.Id) + " enemigos, hash " + Checksum(used));
            }
        }

        /// <summary>After loading, the game moves encounters and enemies out of their Location to the scene root.</summary>
        public static IEnumerable<T> All<T>(Location location)
        {
            return location.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true));
        }

        public static bool IsIn(Component c, Location location) { return c.gameObject.scene == location.gameObject.scene; }

        private static ulong Checksum(IEnumerable<ulong> ids) { return ids.Aggregate(0UL, (a, b) => a ^ b); }

        private static ulong IdOf(Location location, Component c, HashSet<ulong> used)
        {
            var restorable = c.GetComponent<AIRestorable>();
            Vector2 p = restorable != null ? restorable.PositionOrigin : (Vector2)c.transform.position;
            string key = location.Id + "/" + c.name + "/" + Mathf.RoundToInt(p.x * 4f) + "/" + Mathf.RoundToInt(p.y * 4f);
            ulong hash = 14695981039346656037UL; // FNV-1a: string.GetHashCode is not guaranteed equal across machines
            foreach (char ch in key) hash = unchecked((hash ^ ch) * 1099511628211UL);
            while (!used.Add(hash)) hash = unchecked(hash * 1099511628211UL + 1);
            return hash;
        }

        public static IEnumerable<GameObject> Named(string name)
        {
            List<GameObject> objects;
            return named.TryGetValue(name, out objects) ? objects.Where(go => go != null) : Enumerable.Empty<GameObject>();
        }

        public static NetEnemy Find(Enemy enemy)
        {
            NetEnemy net;
            return enemy != null && enemyLookup.TryGetValue(enemy, out net) ? net : null;
        }

        public static NetEnemy Find(ulong id)
        {
            NetEnemy net;
            return enemies.TryGetValue(id, out net) ? net : null;
        }

        public static bool IsPuppet(Enemy enemy)
        {
            NetEnemy net = Find(enemy);
            return net != null && net.Puppet;
        }

        public static ulong IdOf(Destroyable d)
        {
            ulong id;
            return d != null && destroyableIds.TryGetValue(d, out id) ? id : 0;
        }

        private static void Send(Msg type, ulong id) { Coop.Instance.Send(true, type, w => w.Write(id)); }

        // ---------------------------------------------------------------- damage

        public static void SendHit(Destroyable d, float damage)
        {
            ulong id;
            if (!destroyableIds.TryGetValue(d, out id)) return;
            Coop.Instance.Send(true, Msg.Hit, w => { w.Write(id); w.Write(damage); });
        }

        public static void NoteHit(Destroyable d)
        {
            ulong id;
            NetEnemy net;
            if (!destroyableIds.TryGetValue(d, out id) || !enemies.TryGetValue(id, out net)) return;
            net.LastHit = Time.unscaledTime;
            if (d.IsDestroyed) net.DiedAt = Time.unscaledTime;
        }

        public static void SendKill(Destroyable d)
        {
            ulong id;
            if (destroyableIds.TryGetValue(d, out id)) Send(Msg.Kill, id);
        }

        public static void OnHit(ulong id, float damage)
        {
            Destroyable d;
            if (!destroyables.TryGetValue(id, out d) || d == null || d.IsDestroyed) return;
            if (!(damage > 0f)) return;
            if (IsNear(d)) Damage(d, damage);
            else Private.HpCurr.Invoke(d, new object[] { Mathf.Max(0.01f, d.HpCurr - damage) });
        }

        /// <summary>Takes exactly this much HP off, whatever this machine thinks of modifiers or invincibility.</summary>
        private static void Damage(Destroyable d, float damage)
        {
            float defense = d.DefenseMod;
            bool invincible = d.Invincible;
            d.DefenseMod = 1f;
            if (invincible) d.Invincible = false;
            ExactDamage = true;
            try { d.GetDamaged(damage, "", d.transform.position); }
            finally { ExactDamage = false; }
            d.DefenseMod = defense;
            if (invincible) d.Invincible = true;
        }

        public static void OnKill(ulong id, bool quiet)
        {
            Destroyable d;
            if (!destroyables.TryGetValue(id, out d) || d == null || d.IsDestroyed) return;
            if (!quiet && IsNear(d))
            {
                d.Invincible = false;
                d.GetDestroyed();
                return;
            }
            // Out of sight: just make it gone, without explosions, drops or cutscenes.
            Coins.Forget(id);
            Private.IsDestroyed.Invoke(d, new object[] { true });
            Private.HpCurr.Invoke(d, new object[] { 0f });
            NoteHit(d);
            if ((bool)Private.DeactivateOnDestroy.GetValue(d))
                ((GameObject)Private.DestroyTarget.GetValue(d)).SetActive(false);
            Refresh(d.gameObject);
            var prison = d.GetComponentInParent<CrystalNpc>();
            if (prison != null && prison.gameObject != d.gameObject) Refresh(prison.gameObject);
        }

        private static bool IsNear(Component c)
        {
            return GameManager.InGame && c.gameObject.activeInHierarchy
                && ((Vector2)(c.transform.position - Player.Position)).sqrMagnitude < NearDistance * NearDistance;
        }

        // ---------------------------------------------------------------- enemy snapshots

        public static void SendEnemies()
        {
            if (Time.timeScale == 0f) return; // paused here: let the other machine take over
            string location = LocationManager.Current.Id;
            var batch = enemies.Values.Where(e => e.Location == location && e.Enemy != null && !e.Puppet && e.Enemy.Active
                && e.Enemy.gameObject.activeInHierarchy && !e.Enemy.Destroyable.IsDestroyed).ToList();
            int perPacket = 1100 / EnemyBytes;
            for (int start = 0; start < batch.Count; start += perPacket)
            {
                int from = start;
                Coop.Instance.Send(false, Msg.Enemies, w =>
                {
                    w.Write(Time.unscaledTime);
                    for (int i = from; i < Mathf.Min(batch.Count, from + perPacket); i++)
                    {
                        NetEnemy e = batch[i];
                        e.LastSent = Time.unscaledTime;
                        Transform t = e.Enemy.transform;
                        AIPatternManager pattern = PatternOf(e.Enemy);
                        w.Write(e.Id);
                        w.Write(t.position.x);
                        w.Write(t.position.y);
                        w.Write(t.eulerAngles.z);
                        w.Write(e.Enemy.Destroyable.HpCurr);
                        w.Write(PhaseOf(e.Enemy));
                        w.Write(e.Step);
                        w.Write((byte)(pattern == null ? 0 : (int)Private.StepIndex.GetValue(pattern)));
                    }
                });
            }
        }

        private static byte PhaseOf(Enemy enemy)
        {
            var boss = enemy as Boss;
            return boss == null ? (byte)0 : (byte)boss.CurrPhase;
        }

        private static AIPatternManager PatternOf(Enemy enemy)
        {
            if (enemy is Boss)
            {
                var current = (AIPatternManager)Private.BossPattern.GetValue(enemy);
                if (current != null) return current;
            }
            return enemy.PatternManager;
        }

        public static void OnEnemies(BinaryReader r)
        {
            float now = Time.unscaledTime, sentAt = r.ReadSingle();
            Peer from = Coop.Sender;
            from.Clock.Hear(sentAt);
            while (r.BaseStream.Position < r.BaseStream.Length)
            {
                ulong id = r.ReadUInt64();
                var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
                float angle = r.ReadSingle(), hp = r.ReadSingle();
                byte phase = r.ReadByte(), step = r.ReadByte(), stepIndex = r.ReadByte();
                NetEnemy e;
                if (!enemies.TryGetValue(id, out e) || e.Enemy == null) continue;
                // Several simulating it: the lowest number keeps it (the host first). Otherwise whoever is already sending does.
                if (Coop.Me < from.Id && now - e.LastSent < PuppetTimeout) continue;
                if (e.Puppet && e.Owner != from)
                {
                    if (e.Owner.Id < from.Id && now - e.LastSnapshot < PuppetTimeout) continue;
                    e.Puppet = false;
                }
                Destroyable d = e.Enemy.Destroyable;
                if (d.IsDestroyed)
                {
                    // Alive for the partner long after we killed it: it respawned over there and they are fighting it.
                    if (d.Permanent || now - e.DiedAt < 3f) continue;
                    Revive(e);
                }
                if (!e.Puppet) { e.RemoteStep = step; e.Track.Clear(); }
                if (!e.Track.Add(sentAt, pos, angle)) continue;
                e.Puppet = true;
                e.Owner = from;
                e.LastSnapshot = now;
                if (step != e.RemoteStep)
                {
                    e.RemoteStep = step;
                    if (phase == PhaseOf(e.Enemy)) RunStep(e, stepIndex);
                }
                // Hits travel separately, so give them time to land before trusting a difference.
                if (now - e.LastHit > 1f && Mathf.Abs(d.HpCurr - hp) > 0.05f)
                {
                    if (hp < d.HpCurr && IsNear(d)) Damage(d, d.HpCurr - hp);
                    else Private.HpCurr.Invoke(d, new object[] { hp });
                }
            }
        }

        private static void Revive(NetEnemy e)
        {
            e.Enemy.AIRestorable.Restore(e.Enemy.Ambushed);
            if (!e.Enemy.Ambushed && e.Enemy.gameObject.activeInHierarchy) e.Enemy.SetActive(true);
        }

        /// <summary>The owner has just run the step before nextIndex; run it here too so shots and animations match.</summary>
        private static void RunStep(NetEnemy e, int nextIndex)
        {
            AIPatternManager manager = PatternOf(e.Enemy);
            if (manager == null || !manager.Running || !e.Enemy.Active || !e.Enemy.gameObject.activeInHierarchy) return;
            var pattern = (List<PatternStep>)Private.Pattern.GetValue(manager);
            if (pattern.Count == 0 || nextIndex >= pattern.Count) return;
            PatternStep step = pattern[(nextIndex + pattern.Count - 1) % pattern.Count];
            foreach (AIPatternAction action in step.Actions) action.ExecuteAction(Time.time);
            Private.StepIndex.SetValue(manager, nextIndex);
            Private.NextStepTime.SetValue(manager, Time.time + step.StepDuration);
            e.Step++;
        }

        public static void ApplyPuppets()
        {
            foreach (NetEnemy e in enemies.Values)
            {
                if (!e.Puppet) continue;
                if (e.Enemy == null || Time.unscaledTime - e.LastSnapshot > PuppetTimeout) { e.Puppet = false; continue; }
                if (e.Enemy.Destroyable.IsDestroyed) continue;
                Vector2 p;
                float angle;
                e.Track.Now(e.Owner.Clock, out p, out angle);
                // Whatever the local copy tried to do this frame is replaced. Also while it is switched off for being far away:
                // the game decides by its position when to bring it back.
                Transform t = e.Enemy.transform;
                t.position = new Vector3(p.x, p.y, t.position.z);
                t.eulerAngles = new Vector3(0f, 0f, angle);
                // An enemy that followed the partner here, away from its encounter, which the game has switched off.
                if (!e.Enemy.gameObject.activeInHierarchy && ((Vector2)Player.Position - p).sqrMagnitude < NearDistance * NearDistance)
                {
                    var home = e.Enemy.GetComponentInParent<EncounterOpen>(true);
                    if (home != null) home.gameObject.SetActive(true);
                    var ambush = e.Enemy.GetComponentInParent<EncounterHidden>(true);
                    if (ambush != null && CameraManager.Camera.Include(t, e.Enemy.Size)) Scenes.Ambush(ambush);
                }
            }
        }

        public static void ReleaseAll()
        {
            foreach (NetEnemy e in enemies.Values) e.Puppet = false;
            toRefresh.Clear();
            bossesSeen.Clear();
            toJoin = null;
            toJoinWith = null;
        }

        // ---------------------------------------------------------------- closed encounters

        public static void SendEncounter(EncounterClose encounter)
        {
            foreach (var pair in encounters)
                if (pair.Value == encounter) { Send(Msg.Encounter, pair.Key); return; }
        }

        /// <summary>The partner has walked into a closed encounter.</summary>
        public static void OnEncounter(ulong id)
        {
            EncounterClose encounter;
            if (!encounters.TryGetValue(id, out encounter) || encounter == null) return;
            if (encounter.IsRunning || EncounterClose.Current == encounter)
            {
                // Rejoining a fight in progress: tell them which enemies are already dead.
                foreach (Enemy enemy in encounter.GetComponentsInChildren<Enemy>(true))
                {
                    ulong enemyId;
                    if (enemy.Destroyable.IsDestroyed && destroyableIds.TryGetValue(enemy.Destroyable, out enemyId))
                        Send(Msg.QuietKill, enemyId);
                }
                return;
            }
            encounter.Restore();
            toJoin = encounter;
            toJoinWith = Coop.Sender;
            joinUntil = Time.unscaledTime + 10f;
            Join();
        }

        private static void Join()
        {
            if (Time.unscaledTime > joinUntil || EncounterClose.Current != null) { toJoin = null; return; }
            EncounterClose encounter = toJoin;
            var boss = encounter.GetComponentInChildren<Boss>(true);
            // A dungeon boss is for both, wherever the other one is in the dungeon.
            float pull = boss != null && !boss.MiniBoss ? float.MaxValue : EncounterPull;
            if (!toJoinWith.Here || !GameManager.InGame || !Player.Instance.Active || Player.Instance.Destroyable.IsDestroyed
                || Ghost.Down || Vector2.Distance(Player.Position, encounter.transform.position) > pull
                || Vector2.Distance(toJoinWith.Pos, encounter.transform.position) > EncounterPull) return;
            toJoin = null;
            encounter.gameObject.SetActive(true); // far from here, the game switches it off
            if (!encounter.gameObject.activeInHierarchy) return;
            // The fences are about to close: bring this player in.
            bool far = Vector2.Distance(Player.Position, toJoinWith.Pos) > EncounterPull;
            if (far) CameraManager.StopStick();
            Player.Instance.SetPos(toJoinWith.Pos, Vector2.up, far);
            encounter.Begin();
        }

        // ---------------------------------------------------------------- world flags

        public static void OnWorldState(string name)
        {
            if (WorldState.Get(name)) return;
            if (name.EndsWith("BossSeen")) { bossesSeen[name] = Time.unscaledTime + 12f; return; }
            if (name == "Dungeon5Destroyed" && Scenes.Destruction()) return;
            WorldState.Set(name, true);
            List<GameObject> objects;
            bool opens = named.TryGetValue(name, out objects) && objects.Any(go => go != null && go.GetComponent<Lock>() != null);
            // What explains the flag may be right behind: a kill, or the scene that shows a door opening.
            Postpone(name, opens ? 1.2f : 0.25f);
        }

        public static void Postpone(string name, float seconds)
        {
            float due;
            toRefresh.TryGetValue(name, out due);
            toRefresh[name] = Mathf.Max(due, Time.unscaledTime + seconds);
        }

        public static void Forget(string name) { toRefresh.Remove(name); }

        public static void Tick()
        {
            if (!GameManager.InGame) return;
            Items.Tick();
            if (toJoin != null) Join();
            if (bossesSeen.Count > 0 && EncounterClose.Current == null)
                foreach (string name in bossesSeen.Where(p => Time.unscaledTime >= p.Value).Select(p => p.Key).ToList())
                {
                    bossesSeen.Remove(name);
                    WorldState.Set(name, true);
                }
            if (toRefresh.Count == 0) return;
            foreach (string name in toRefresh.Where(p => Time.unscaledTime >= p.Value).Select(p => p.Key).ToList())
            {
                toRefresh.Remove(name);
                List<GameObject> objects;
                if (!named.TryGetValue(name, out objects)) continue;
                if (objects.Any(go => go != null && Races.Busy(go))) { Postpone(name, 1f); continue; }
                foreach (GameObject go in objects)
                {
                    // Destructibles are handled by their own kill message.
                    if (go == null || go.GetComponent<Destroyable>() != null) continue;
                    // An item collected here hides itself when its scene ends.
                    if (Items.CollectedHere(name) && go.GetComponent<Pickup>() != null) continue;
                    if (go.GetComponent<CrystalNpc>() != null && go.activeInHierarchy) continue;
                    Refresh(go);
                    var torch = go.GetComponent<UnlockerTorch>();
                    if (torch != null) Switches.CheckGroup(torch);
                }
            }
        }

        /// <summary>Makes an object re-read its state from WorldState, the way it does when a save is loaded.</summary>
        public static void Refresh(GameObject go)
        {
            Refreshing = true;
            try
            {
                foreach (MiniBehaviour mb in go.GetComponents<MiniBehaviour>())
                {
                    if (mb is Destroyable || mb is Enemy || mb is AIRestorable || mb is EncounterHidden || mb is EncounterOpen
                        || mb is EncounterWave || mb is CrystalBoss) continue;
                    var encounter = mb as EncounterClose;
                    if (encounter == null) Private.OnGameStateLoaded.Invoke(mb, null);
                    else if (!encounter.IsRunning && EncounterClose.Current != encounter)
                    {
                        encounter.Collider.gameObject.SetActive(false);
                        foreach (GroundCrack crack in encounter.GetComponentsInChildren<GroundCrack>(true)) crack.UpdateState(true);
                    }
                    if (mb is CrystalNpc) Private.Raise(typeof(CrystalNpc), "Freed");
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Refrescando " + go.name + ": " + e); }
            finally { Refreshing = false; }
        }
    }

    /// <summary>Private members of the game that the mod needs.</summary>
    public static class Private
    {
        public static readonly FieldInfo BombHitEnemies = Field(typeof(Bomb), "enemiesDamaged");
        public static readonly FieldInfo BombHitDecoration = Field(typeof(Bomb), "decorationDamaged");
        public static readonly FieldInfo DeactivateOnDestroy = Field(typeof(Destroyable), "deactivateOnDestroy");
        public static readonly FieldInfo DestroyTarget = Field(typeof(Destroyable), "targetToDeactivateOnDestroy");
        public static readonly FieldInfo BossPattern = Field(typeof(Boss), "currPattern");
        public static readonly FieldInfo Pattern = Field(typeof(AIPatternManager), "pattern");
        public static readonly FieldInfo StepIndex = Field(typeof(AIPatternManager), "stepIndex");
        public static readonly FieldInfo NextStepTime = Field(typeof(AIPatternManager), "nextStepTime");
        public static readonly FieldInfo ButtonPressed = Field(typeof(Unlocker), "activated");
        public static readonly FieldInfo ButtonKey = Field(typeof(Unlocker), "keyUse");
        public static readonly FieldInfo SafePos = Field(typeof(SurfaceHandler), "safePos");
        public static readonly MethodInfo UpdateButton = AccessTools.Method(typeof(Unlocker), "UpdateView");
        public static readonly MethodInfo StartRace = AccessTools.Method(typeof(RaceManager), "StartRace");
        public static readonly MethodInfo StopRace = AccessTools.Method(typeof(RaceManager), "StopRace");
        public static readonly MethodInfo HpCurr = AccessTools.PropertySetter(typeof(Destroyable), "HpCurr");
        public static readonly MethodInfo IsDestroyed = AccessTools.PropertySetter(typeof(BaseDestroyable), "IsDestroyed");
        public static readonly MethodInfo OnGameStateLoaded = AccessTools.Method(typeof(MiniBehaviour), "OnGameStateLoaded");

        /// <summary>What ScarabPickup does when the player touches it, besides collecting it.</summary>
        public static void Catch(ScarabPickup scarab)
        {
            var fx = scarab.GetComponent<ScarabPickupFx>();
            FieldInfo state = Field(typeof(ScarabPickup), "state");
            if ((int)state.GetValue(scarab) == 0) fx.Reveal(); // still hidden here
            state.SetValue(scarab, Enum.ToObject(state.FieldType, 2));
            fx.GetCaught();
            scarab.GetComponent<ScarabPickupMove>().SetMoving(false);
        }

        public static ES3Settings SaveCache { get { return (ES3Settings)Field(typeof(SaveManager), "cacheSettings").GetValue(null); } }

        private static FieldInfo Field(Type type, string name)
        {
            FieldInfo field = AccessTools.Field(type, name);
            if (field == null) throw new MissingFieldException(type.Name, name);
            return field;
        }

        /// <summary>Fires one of the game's static events.</summary>
        public static void Raise(Type type, string eventName, params object[] args)
        {
            var handlers = (Delegate)Field(type, eventName).GetValue(null);
            if (handlers != null) handlers.DynamicInvoke(args);
        }
    }
}

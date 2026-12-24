using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Steamworks;
using UnityEngine;

namespace MinishootCoop
{
    public enum Msg : byte
    {
        Hello, Save, State, Enemies, Shots, Bomb, Hit, Kill, QuietKill, World, Progress, Encounter, Press, Trip, Pickup, Health, Profile, Coins, Purse, Roster, Race, Stun, WorldOff, Open, Slow, Score, Bye, Say, Emote, Ping, Name
    }

    /// <summary>
    /// Session life cycle and the other players' ships. The host's save is the game being played: each guest loads a copy
    /// of it into its own slot (GuestSlot), and from then on everybody exchanges events, which the host passes along.
    /// </summary>
    public class Coop : MonoBehaviour
    {
        public const int GuestSlot = 99;
        private const int MaxSave = 32 * 1024 * 1024;
        private const float SendInterval = 0.05f;
        private const float Timeout = 30f;
        private const int ShotBytes = 21;

        private struct Shot { public byte Prefab; public Vector2 Pos; public float Angle, Speed, Range; }

        public static Coop Instance;

        // Session
        private Room room;
        private bool host;
        private bool lan;
        private bool joined; // a guest running its copy of the game
        private bool guestLoading;
        private bool guestLaunched;
        private float nextSend;
        private uint sendTick;
        private readonly List<byte[]> pending = new List<byte[]>();
        private readonly List<Shot> shots = new List<Shot>();
        // Frames start with who sent them. Never 0, which is how the greeting starts (in every version of the mod).
        private const byte FirstId = 100;
        private const float SaveSeconds = 30f;

        private readonly List<Peer> peers = new List<Peer>();
        private float hostHealth = 1f;
        private bool teleporting;
        private bool joinHostOnLoad;
        private byte lastVisited;

        /// <summary>The other players.</summary>
        public static List<Peer> Peers { get { return Instance.peers; } }
        /// <summary>This player's number.</summary>
        public static byte Me { get; private set; }
        /// <summary>This player's colour: an index of Peer.Colors.</summary>
        public static byte MyLook { get { return Menu.Look >= 0 ? (byte)Menu.Look : Me; } }
        public static Color MyColor { get { return Peer.Colors[MyLook % Peer.Colors.Length]; } }
        public static string MyName { get { return Menu.Nickname != "" ? Menu.Nickname : SteamManager.Initialized ? SteamFriends.GetPersonaName() : ""; } }

        /// <summary>How many are playing, counting this one.</summary>
        public static int Players { get { return 1 + Peers.Count(p => p.Synced || !Instance.host); } }

        /// <summary>Who sent the message being applied.</summary>
        public static Peer Sender { get; private set; }

        public string Status = "Sin conexión";
        public float StatusUntil;

        private bool Synced { get { return host ? peers.Any(p => p.Synced) : joined; } }

        public bool HasSession { get { return room != null || peers.Count > 0; } }
        public bool Playing { get { return Synced; } }
        public bool IsLanHost { get { return lan && host; } }
        public bool CanInvite { get { return host && room is SteamRoom && ((SteamRoom)room).HasLobby && peers.Count < Room.MaxPlayers - 1; } }
        public bool IsHost { get { return host; } }

        /// <summary>True while an event that came from the partner is being applied, so it is not echoed back.</summary>
        public static bool Applying;

        /// <summary>Whether a local game event should be sent to the partner.</summary>
        public static bool Sharing { get { return Instance.Synced && !Applying && GameManager.State == GameState.Game; } }

        public static bool OnGuestSave { get { return SaveManager.CurrentSlot == GuestSlot; } }

        /// <summary>Somebody else is in the location we are looking at.</summary>
        public static bool PartnerHere { get { return Peers.Any(p => p.Here); } }

        /// <summary>The closest of the others in this location, or null.</summary>
        public static Peer Nearest(Vector2 from, bool standing = false)
        {
            Peer best = null;
            foreach (Peer p in Peers)
                if (p.Here && !(standing && p.Down) && (best == null || (p.Pos - from).sqrMagnitude < (best.Pos - from).sqrMagnitude)) best = p;
            return best;
        }

        /// <summary>How many times tougher enemies are, as chosen by the host.</summary>
        public static float EnemyHealth { get { return !Instance.Synced ? 1f : Instance.host ? Menu.EnemyHealth : Instance.hostHealth; } }

        public void SendHealth()
        {
            if (host) Send(true, Msg.Health, w => w.Write(Menu.EnemyHealth));
        }

        private void Awake()
        {
            Instance = this;
            GameManager.GamePostLoaded += World.Index;
            GameManager.GameStateLoaded += OnGameStateLoaded;
            Player.StatsChanged += delegate { foreach (Peer p in peers) p.Ship.Drop(); };
        }

        // ---------------------------------------------------------------- session

        public void HostSteam() { Leave(""); Open(SteamRoom.Host(), null, true, false, "Creando sala de Steam..."); }

        public void JoinSteam(CSteamID lobby) { Leave(""); Join(() => Open(SteamRoom.Join(lobby), null, false, false, "Entrando a la sala de Steam...")); }

        public void JoinLan(string ip) { Leave(""); Join(() => Open(null, new TcpLink(ip), false, true, "Conectando a " + ip + "...")); }

        private void Join(Action connect)
        {
            reconnect = connect;
            connect();
        }

        // After losing the host, a guest who was playing keeps trying the same way in for a while.
        private const float RetrySeconds = 90f;
        private const float RetryEvery = 5f;
        private Action reconnect;
        private float retryUntil, nextRetry;

        public bool Reconnecting { get { return retryUntil > 0f; } }

        private void TryAgain()
        {
            if (Time.unscaledTime > retryUntil) { Leave("No se pudo volver a la partida"); return; }
            if (HasSession || Time.unscaledTime < nextRetry) return;
            nextRetry = Time.unscaledTime + RetryEvery;
            reconnect();
            SetStatus("Se cortó. Volviendo a entrar...");
        }

        public void HostLan()
        {
            Leave("");
            try { Open(new TcpRoom(), null, true, true, "Esperando a tus compañeros en LAN (puerto TCP " + TcpLink.Port + ", hasta " + Room.MaxPlayers + " jugadores)..."); }
            catch (System.Net.Sockets.SocketException e) { SetStatus("No se pudo abrir el puerto " + TcpLink.Port + ": " + e.Message); }
        }

        public void Invite() { ((SteamRoom)room).Invite(); }

        private void Open(Room newRoom, Link toHost, bool asHost, bool overLan, string status)
        {
            End(status);
            room = newRoom;
            host = asHost;
            lan = overLan;
            Me = 0;
            if (toHost != null) peers.Add(new Peer(0, toHost));
        }

        /// <summary>For good: nobody has to wait for this player, nor this player try to come back.</summary>
        public void Leave(string reason)
        {
            retryUntil = 0f;
            foreach (Peer p in peers)
                if (p.Link != null && p.Greeted && p.Link.Connected) p.Link.Send(Frame(Me, Msg.Bye, w => { }), true);
            End(reason);
            Score.Finish();
        }

        private void End(string reason)
        {
            if (joined) Profile.Tick(true);
            foreach (Peer p in peers)
            {
                if (p.Link != null) p.Link.Close();
                p.Ship.Drop();
            }
            peers.Clear();
            if (room != null) room.Close();
            room = null;
            joined = guestLoading = guestLaunched = joinHostOnLoad = false;
            pending.Clear();
            shots.Clear();
            World.ReleaseAll();
            Switches.Reset();
            Items.Reset();
            Coins.Reset();
            Races.Reset();
            Slow.Reset();
            Talk.Reset();
            if (GameManager.InGame) Ghost.DieForReal(); // nobody is left to revive us
            if (reason != "") SetStatus(reason);
        }

        /// <summary>The host goes on without them.</summary>
        private void Drop(Peer peer, string why)
        {
            peers.Remove(peer);
            peer.Link.Close();
            peer.Ship.Drop();
            if (peer.Greeted)
            {
                SendRoster();
                Menu.Notify(peer.Name + " se fue");
            }
            SetStatus(peer.Name + ": " + why);
            SendHealth();
        }

        private void Lost(Peer peer, string why)
        {
            if (host) { Drop(peer, why); return; }
            if (joined && !peer.Link.Left) { retryUntil = Time.unscaledTime + RetrySeconds; nextRetry = Time.unscaledTime + 2f; }
            if (Reconnecting) End("Se cortó. Volviendo a entrar...");
            else Leave(why == "" ? "Conexión terminada" : peer.Greeted ? why : "No se pudo entrar: " + why + " (¿partida llena?)");
        }

        public void SetStatus(string text)
        {
            Status = text;
            StatusUntil = Time.unscaledTime + 6f;
            Plugin.Log.LogInfo(text);
        }

        /// <summary>A save slot is about to be launched (own save, or the host's copy on the guest).</summary>
        public void OnLaunchingSave()
        {
            if (Player.Instance != null) Ghost.Clear();
            Items.Reset();
            Coins.Reset();
            Races.Reset();
            if (!HasSession) return;
            if (host) foreach (Peer p in peers) p.Synced = false; // the new game is sent to the guests once it is running
            else if (!OnGuestSave) Leave("Saliste del coop para jugar tu partida");
        }

        private void OnGameStateLoaded()
        {
            World.Index();
            if (OnGuestSave) GameManager.Instance.skipIntro = false;
            if (guestLoading && OnGuestSave) guestLaunched = true;
        }

        private void Update()
        {
            if (Reconnecting) TryAgain();
            if (!HasSession) return;
            Link arrived;
            if (room != null)
            {
                room.Tick();
                while (room.Accept(out arrived)) Welcome(arrived);
                if (room.Closed != null) { if (Reconnecting) End(room.Closed); else Leave(room.Closed); return; }
            }
            foreach (Peer p in peers.Where(p => p.Link != null).ToArray())
            {
                byte[] data;
                // Before answering anything: whoever has not been greeted throws the rest away, their own number included.
                if (p.Link.Connected && !p.HelloSent)
                {
                    p.HelloSent = true;
                    p.LastReceived = Time.unscaledTime;
                    p.Link.Send(Frame(null, Msg.Hello, delegate(BinaryWriter w)
                    {
                        w.Write(Plugin.Version);
                        w.Write(GameManager.BuildSettings.Version.ToString());
                        w.Write(MyName);
                    }), true);
                }
                // A closed link may still hold the message that explains why it was closed.
                while (peers.Contains(p) && (p.HelloSent || p.Link.Closed != null) && p.Link.Receive(out data)) Receive(p, data);
                if (!peers.Contains(p)) continue;
                if (p.Link.Closed != null) { Lost(p, p.Link.Closed); continue; }
                if (!p.Link.Connected) { p.LastReceived = Time.unscaledTime; continue; }
                if (Time.unscaledTime - p.LastReceived > Timeout) Lost(p, "Se perdió la conexión");
            }
            if (!HasSession) return;

            if (host) TrySendSave();
            else if (guestLaunched && GameManager.InGame) FinishGuestLoad();

            if (Time.unscaledTime >= nextSend)
            {
                nextSend = Mathf.Max(nextSend + SendInterval, Time.unscaledTime);
                SendState();
            }
            World.Tick();
            if (joined) Profile.Tick();
            if (Synced) { Coins.Tick(); Progress.Tick(); Score.Tick(); }
            Ghost.Tick();
        }

        private void Welcome(Link link)
        {
            if (!host) { peers.Add(new Peer(0, link)); return; }
            byte id = 1;
            while (peers.Any(p => p.Id == id)) id++;
            if (id < Room.MaxPlayers) peers.Add(new Peer(id, link));
            else link.Close();
        }

        private void LateUpdate()
        {
            Ghost.DrawSpots(transform);
            Avatar.PaintOwn(HasSession ? Menu.Look : -1);
            Avatar.DressOwn(HasSession && GameManager.InGame);
            if (!Synced) return;
            World.ApplyPuppets();
            foreach (Peer p in peers) p.Ship.Update();
        }

        private void TrySendSave()
        {
            if (!GameManager.InGame || PlayerState.Crystalized || !peers.Any(p => p.Greeted && !p.Synced)) return;
            SaveManager.SaveSlot(true);
            SaveManager.StoreSaveFile(true);
            byte[] save = Compress(File.ReadAllBytes(new ES3Settings(SaveManager.CurrentFile).FullPath));
            foreach (Peer p in peers.Where(p => p.Greeted && !p.Synced))
            {
                SendTo(p, true, Msg.Save, w => w.Write(save));
                p.Synced = true;
                p.PurseChanges = 0;
                p.LastReceived = Time.unscaledTime + SaveSeconds; // loading takes its time
            }
            SendHealth();
            SetStatus("Jugando con " + Names());
        }

        private string Names() { return string.Join(", ", peers.Where(p => p.Greeted).Select(p => p.Name).ToArray()); }

        private IEnumerator LoadHostSave(byte[] save)
        {
            guestLoading = true;
            guestLaunched = joined = false;
            pending.Clear();
            Peer session = peers[0];
            SetStatus("Cargando la partida de " + session.Name + "...");
            while (GameManager.State != GameState.Title && !GameManager.InGame) yield return null;
            if (GameManager.InGame)
            {
                UIManager.OpenTitle(); // also stores the guest's own save
                yield return null;
            }
            if (!peers.Contains(session)) yield break;
            string file = SaveManager.GetFileName(GuestSlot);
            SaveManager.DeleteFileAndBackup(file);
            File.WriteAllBytes(new ES3Settings(file).FullPath, save);
            SaveManager.CurrentSlot = GuestSlot;
            // CheckSaveFile only uses its argument to decide whether the intro plays, and to index the title buttons.
            GameManager.Instance.skipIntro = true;
            GameManager.Instance.CheckSaveFile(0);
        }

        private void FinishGuestLoad()
        {
            guestLoading = guestLaunched = false;
            joined = true;
            retryUntil = 0f;
            joinHostOnLoad = true;
            Profile.Started();
            byte[][] waiting = pending.ToArray();
            pending.Clear();
            foreach (byte[] data in waiting) Handle(data);
            SetStatus("Jugando con " + Names());
        }

        // ---------------------------------------------------------------- messages

        private static byte[] Frame(byte? from, Msg type, Action<BinaryWriter> body)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                if (from.HasValue) writer.Write((byte)(FirstId + from.Value));
                writer.Write((byte)type);
                body(writer);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>To everybody who is playing.</summary>
        public void Send(bool reliable, Msg type, Action<BinaryWriter> body) { Pass(Frame(Me, type, body), reliable, type, null); }

        public void SendTo(Peer peer, bool reliable, Msg type, Action<BinaryWriter> body) { peer.Link.Send(Frame(Me, type, body), reliable); }

        private void Pass(byte[] frame, bool reliable, Msg type, Peer except)
        {
            foreach (Peer p in peers)
                // State also tells those who are loading that the connection is alive.
                if (p != except && p.Link != null && p.Greeted && (p.Synced || !host || type == Msg.State || type == Msg.Name)) p.Link.Send(frame, reliable);
        }

        /// <summary>It was changed in the middle of the game.</summary>
        public void TellName() { if (HasSession) Send(true, Msg.Name, w => w.Write(MyName)); }

        /// <summary>Between one guest and the host: the others do not get it.</summary>
        private static bool ForTwo(Msg type) { return type == Msg.Save || type == Msg.Profile || type == Msg.Purse || type == Msg.Roster || type == Msg.Health || type == Msg.Bye; }

        private static bool Volatile(Msg type) { return type == Msg.State || type == Msg.Enemies || type == Msg.Shots; }

        /// <summary>Something arrived through a link.</summary>
        private void Receive(Peer from, byte[] data)
        {
            from.LastReceived = Mathf.Max(from.LastReceived, Time.unscaledTime);
            if (!from.Greeted)
            {
                if (data.Length == 0 || data[0] != (byte)Msg.Hello) return;
                try { using (var r = new BinaryReader(new MemoryStream(data, 1, data.Length - 1))) OnHello(from, r); }
                catch (IOException) { Lost(from, "Datos inválidos del otro jugador"); }
                return;
            }
            if (data.Length < 2) return;
            if (host)
            {
                data[0] = (byte)(FirstId + from.Id); // nobody speaks for another
                var type = (Msg)data[1];
                if (!from.Synced && type != Msg.State && type != Msg.Bye && type != Msg.Name) return;
                if (!ForTwo(type)) Pass(data, !Volatile(type), type, from);
            }
            Handle(data);
        }

        private void Handle(byte[] data)
        {
            int id = data[0] - FirstId;
            Peer from = peers.FirstOrDefault(p => p.Id == id);
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, 2, data.Length - 2)))
                {
                    var type = (Msg)data[1];
                    if (!host && id == 0 && type == Msg.Roster) { OnRoster(r); return; }
                    if (!host && id == 0 && type == Msg.Save)
                    {
                        StopAllCoroutines();
                        teleporting = false;
                        StartCoroutine(LoadHostSave(Decompress(r.ReadBytes(data.Length))));
                        return;
                    }
                    if (from == null) return;
                    if (type == Msg.Bye)
                    {
                        if (host) Drop(from, "salió"); else if (id == 0) Leave(from.Name + " cerró la partida");
                        return;
                    }
                    if (type == Msg.State) { OnState(from, r); return; }
                    if (type == Msg.Name)
                    {
                        string before = from.Name;
                        from.Name = CleanName(r.ReadString());
                        if (from.Name != before) Menu.Notify(before + " ahora es " + from.Name);
                        return;
                    }
                    if (guestLoading) { if (!Volatile(type)) pending.Add(data); return; }
                    if (!Synced) return;
                    Applying = true;
                    Sender = from;
                    try { Dispatch(type, r); }
                    finally { Applying = false; }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(e);
                if (!(e is EndOfStreamException || e is InvalidDataException) || from == null) return;
                if (!host) Leave("Datos inválidos del otro jugador");
                else Drop(from, "Datos inválidos");
            }
        }

        private void Dispatch(Msg type, BinaryReader r)
        {
            switch (type)
            {
                case Msg.Enemies: World.OnEnemies(r); break;
                case Msg.Shots: OnShots(r); break;
                case Msg.Bomb: OnBomb(r); break;
                case Msg.Hit: World.OnHit(r.ReadUInt64(), r.ReadSingle()); break;
                case Msg.Kill: World.OnKill(r.ReadUInt64(), false); break;
                case Msg.QuietKill: World.OnKill(r.ReadUInt64(), true); break;
                case Msg.World: World.OnWorldState(r.ReadString()); break;
                case Msg.Progress: Progress.Receive(r); break;
                case Msg.Slow: Slow.Receive(r); break;
                case Msg.Score: Score.Receive(r); break;
                case Msg.Say: Talk.OnSay(r.ReadByte()); break;
                case Msg.Emote: Talk.OnEmote(r.ReadByte()); break;
                case Msg.Ping: Talk.OnPing(new Vector2(r.ReadSingle(), r.ReadSingle())); break;
                case Msg.Press: Switches.OnPress(r.ReadUInt64()); break;
                case Msg.Stun: Scenes.OnStun(r); break;
                case Msg.WorldOff: WorldState.Set(r.ReadString(), false); break;
                case Msg.Open: Switches.OnOpen(r.ReadUInt64()); break;
                case Msg.Race: Races.OnMessage(r); break;
                case Msg.Trip: Switches.OnTrip(r); break;
                case Msg.Coins: Coins.Receive(r); break;
                case Msg.Purse: Coins.OnPurse(r); break;
                case Msg.Profile: Profile.Receive(r); break;
                case Msg.Pickup: Items.OnPickup(r); break;
                case Msg.Health: if (Sender.Id == 0) hostHealth = Mathf.Clamp(r.ReadSingle(), 0.1f, 100f); break;
                case Msg.Encounter: World.OnEncounter(r.ReadUInt64()); break;
            }
        }

        private void OnHello(Peer peer, BinaryReader r)
        {
            string mod = r.ReadString(), game = r.ReadString(), name = r.ReadString();
            peer.Name = CleanName(name);
            string problem = VersionProblem(peer.Name, mod, game);
            if (problem != null)
            {
                if (host) { Drop(peer, ""); SetStatus(problem); } else Leave(problem);
                StatusUntil = Time.unscaledTime + 15f; // there is something to do about it
                return;
            }
            peer.Greeted = true;
            if (host) SendRoster();
            SetStatus(peer.Name + " se conectó" + (host && !GameManager.InGame ? ". Cargá una partida para empezar" : ""));
        }

        /// <summary>Who has to update what, or null when they can play together.</summary>
        public static string VersionProblem(string who, string mod, string game)
        {
            string mine = GameManager.BuildSettings.Version.ToString();
            if (mod != Plugin.Version)
            {
                System.Version theirs;
                bool older = !System.Version.TryParse(mod, out theirs) || theirs < new System.Version(Plugin.Version);
                return "Versiones distintas del mod: " + who + " tiene la " + (mod == "" ? "0.6.0 o anterior" : mod) + " y vos la " + Plugin.Version
                    + ". " + (older ? "Tiene que actualizar " + who : "Tenés que actualizar vos");
            }
            return game == mine ? null : "Versiones distintas del juego: " + who + " tiene la " + game + " y vos la " + mine + ". Actualicen el juego";
        }

        private static string CleanName(string name) { return name == "" ? "Compañero" : name.Length > 32 ? name.Substring(0, 32) : name; }

        /// <summary>Who is who. Guests know each other only through this list.</summary>
        private void SendRoster()
        {
            Peer[] all = peers.Where(p => p.Greeted).ToArray();
            foreach (Peer to in all)
                SendTo(to, true, Msg.Roster, delegate(BinaryWriter w)
                {
                    w.Write(to.Id);
                    w.Write((byte)(all.Length - 1));
                    foreach (Peer p in all.Where(p => p != to)) { w.Write(p.Id); w.Write(p.Name); }
                });
        }

        private void OnRoster(BinaryReader r)
        {
            Me = r.ReadByte();
            var names = new Dictionary<byte, string>();
            for (int left = r.ReadByte(); left > 0; left--) { byte id = r.ReadByte(); names[id] = CleanName(r.ReadString()); }
            foreach (Peer gone in peers.Where(p => p.Id != 0 && !names.ContainsKey(p.Id)).ToArray())
            {
                gone.Ship.Drop();
                peers.Remove(gone);
                Menu.Notify(gone.Name + " se fue");
            }
            foreach (var pair in names)
            {
                if (peers.Any(p => p.Id == pair.Key)) continue;
                peers.Add(new Peer(pair.Key, null) { Name = pair.Value, Greeted = true });
                Menu.Notify(pair.Value + " está en la partida");
            }
        }

        private void SendState()
        {
            bool inGame = Synced && GameManager.InGame && LocationManager.Current != null;
            Send(false, Msg.State, delegate(BinaryWriter w)
            {
                w.Write(++sendTick);
                w.Write(inGame ? LocationManager.Current.Id : "");
                if (!inGame) return;
                Player p = Player.Instance;
                w.Write(Time.unscaledTime);
                Avatar.Write(w);
                w.Write(!p.Destroyable.IsDestroyed && p.gameObject.activeInHierarchy);
                w.Write(Ghost.Down);
                w.Write(Ghost.DeathPos.x);
                w.Write(Ghost.DeathPos.y);
                Peer revived = Ghost.BeingRevived;
                w.Write(revived == null ? Me : revived.Id);
                w.Write(revived == null ? 0f : revived.RevivedByMe);
                w.Write((byte)Mathf.Clamp(Mathf.CeilToInt(p.Destroyable.HpCurr), 0, 255));
                w.Write((byte)Mathf.Clamp(p.Destroyable.HpMax, 0, 255));
                w.Write((byte)Menu.Trail);
                w.Write((byte)Menu.Hat);
                w.Write(MyLook);
            });
            if (!inGame) { shots.Clear(); return; }
            for (int start = 0; start < shots.Count; start += 1100 / ShotBytes)
            {
                int from = start;
                Send(false, Msg.Shots, delegate(BinaryWriter w)
                {
                    for (int i = from; i < Mathf.Min(shots.Count, from + 1100 / ShotBytes); i++)
                    {
                        Shot s = shots[i];
                        w.Write(s.Prefab);
                        w.Write(s.Pos.x);
                        w.Write(s.Pos.y);
                        w.Write(s.Angle);
                        w.Write(s.Speed);
                        w.Write(s.Range);
                    }
                });
            }
            shots.Clear();
            World.SendEnemies();
        }

        private void OnState(Peer peer, BinaryReader r)
        {
            uint tick = r.ReadUInt32();
            if (tick <= peer.Tick) return; // arrived out of order
            peer.Tick = tick;
            peer.Location = r.ReadString();
            if (peer.Location == "") { peer.Alive = false; return; }
            float sentAt = r.ReadSingle();
            peer.Clock.Hear(sentAt);
            peer.Pos = peer.Ship.Read(r, sentAt);
            if (peer.Location == SRScenes.Overworld.name) peer.Outside = peer.Pos;
            peer.Alive = r.ReadBoolean();
            peer.Down = r.ReadBoolean();
            peer.DeathPos = new Vector2(r.ReadSingle(), r.ReadSingle());
            peer.RevivingWho = r.ReadByte();
            peer.Reviving = r.ReadSingle();
            peer.Hp = r.ReadByte();
            peer.HpMax = r.ReadByte();
            peer.Trail = r.ReadByte();
            peer.Hat = r.ReadByte();
            byte look = r.ReadByte();
            if (look != peer.Look) { peer.Look = look; peer.Ship.Drop(); }
            peer.Seen = Time.unscaledTime;
            if (joinHostOnLoad && joined && peer.Id == 0 && Player.Instance.Active)
            {
                joinHostOnLoad = false;
                TeleportTo(peer);
            }
        }

        // ---------------------------------------------------------------- shots and bombs (visual copies)

        private static Bullet PrefabAt(int index)
        {
            Bullet[] own = PlayerData.BulletTypes, ally = PlayerData.BulletAllyTypes;
            return index < own.Length ? own[index] : index - own.Length < ally.Length ? ally[index - own.Length] : null;
        }

        /// <summary>Index shared by both machines for a player's or ally's bullet prefab, or -1 for enemy bullets.</summary>
        public static int PrefabIndex(Bullet prefab)
        {
            int at = Array.IndexOf(PlayerData.BulletTypes, prefab);
            if (at >= 0) return at;
            at = Array.IndexOf(PlayerData.BulletAllyTypes, prefab);
            return at < 0 ? -1 : at + PlayerData.BulletTypes.Length;
        }

        public void RecordShot(int prefab, Bullet bullet, BulletData data)
        {
            if (!Sharing) return;
            shots.Add(new Shot
            {
                Prefab = (byte)prefab, Pos = bullet.transform.position, Angle = bullet.transform.eulerAngles.z,
                Speed = data.Speed, Range = data.Range
            });
        }

        private void OnShots(BinaryReader r)
        {
            bool visible = Sender.Here && GameManager.InGame;
            while (r.BaseStream.Position < r.BaseStream.Length)
            {
                Bullet prefab = PrefabAt(r.ReadByte());
                var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
                float angle = r.ReadSingle();
                var data = new BulletData { Speed = r.ReadSingle(), Range = r.ReadSingle() };
                if (!visible || prefab == null) continue;
                Bullet bullet = EmissionPools.Get(prefab).Draw();
                bullet.transform.position = pos;
                bullet.Launch(data, 1f, angle, Vector2.zero);
                bullet.transform.localScale = Vector3.one;
                bullet.Damage = 0f; // the shooter's machine reports the hits
            }
        }

        private void OnBomb(BinaryReader r)
        {
            int level = r.ReadByte();
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            if (!Sender.Here || level >= PlayerData.BombTypes.Length) return;
            Bomb bomb = EmissionPools.Get(PlayerData.BombTypes[level]).Draw();
            bomb.Fire(pos);
            // Still clears enemy bullets here, but its damage is reported by the machine that dropped it.
            Private.BombHitEnemies.SetValue(bomb, true);
            Private.BombHitDecoration.SetValue(bomb, true);
        }

        // ---------------------------------------------------------------- the others on screen

        /// <summary>To another player; each time, to the next one.</summary>
        public void TeleportToPartner()
        {
            if (Ghost.Down) { Ghost.DieForReal(); return; } // same key: give up waiting
            Peer next = peers.Where(p => p.Alive).OrderBy(p => p.Id <= lastVisited).ThenBy(p => p.Id).FirstOrDefault();
            if (next != null) TeleportTo(next);
        }

        public void TeleportTo(Peer peer)
        {
            if (teleporting || Ghost.Down || !Synced || !peer.Alive || !GameManager.InGame || !Player.Instance.Active
                || PauseManager.IsPaused || EncounterClose.Current != null) return;
            lastVisited = peer.Id;
            StartCoroutine(Teleport(peer));
        }

        private IEnumerator Teleport(Peer peer)
        {
            teleporting = true;
            string location = peer.Location;
            Player.Instance.SetActive(false, true);
            if (!LocationManager.AllLocationsLoaded.ContainsKey(location))
                yield return GameManager.Instance.StartCoroutine(GameManager.Instance.LoadLocation(location));
            if (LocationManager.AllLocationsLoaded.ContainsKey(location) && location == peer.Location)
            {
                // A camera trigger of the place we leave would keep holding the camera.
                CameraManager.StopStick();
                CameraManager.Instance.ZoomControl = 0f;
                Player.Instance.SetPos(peer.Pos, Vector2.up);
                if (LocationManager.Current.Id != location) LocationManager.SetLocation(location, false);
            }
            Player.Instance.SetActive(true, true);
            teleporting = false;
        }

        // ---------------------------------------------------------------- helpers

        private static byte[] Compress(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress)) gzip.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        private static byte[] Decompress(byte[] data)
        {
            using (var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[16384];
                for (int n; (n = gzip.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    output.Write(buffer, 0, n);
                    if (output.Length > MaxSave) throw new InvalidDataException("save too large");
                }
                return output.ToArray();
            }
        }
    }
}

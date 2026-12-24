using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Steamworks;

namespace MinishootCoop
{
    /// <summary>One connection between two machines. All members are called from the Unity main thread.</summary>
    public abstract class Link
    {
        public volatile bool Connected;
        /// <summary>Non-null once the connection is over, with the reason to show the player.</summary>
        public volatile string Closed;
        /// <summary>They walked out of the room, so there is nobody to go back to.</summary>
        public bool Left;
        public abstract void Send(byte[] data, bool reliable);
        public abstract bool Receive(out byte[] data);
        public abstract void Close();
    }

    /// <summary>Where links come from: a listening port, or a Steam lobby.</summary>
    public abstract class Room
    {
        public const int MaxPlayers = 4;
        public volatile string Closed;
        protected readonly ConcurrentQueue<Link> arrivals = new ConcurrentQueue<Link>();

        public bool Accept(out Link link) { return arrivals.TryDequeue(out link); }
        public virtual void Tick() { }
        public abstract void Close();
    }

    /// <summary>LAN: length-prefixed frames over TCP. Sockets live on background threads.</summary>
    public class TcpLink : Link
    {
        public static int Port = 47777;
        private const int MaxFrame = 8 * 1024 * 1024;

        private readonly ConcurrentQueue<byte[]> inbox = new ConcurrentQueue<byte[]>();
        private readonly BlockingCollection<byte[]> outbox = new BlockingCollection<byte[]>();
        private TcpClient client;
        private volatile bool closing;

        public TcpLink(TcpClient accepted) { Run(delegate { client = accepted; }); }

        public TcpLink(string ip)
        {
            Run(delegate
            {
                client = new TcpClient();
                if (!client.ConnectAsync(ip, Port).Wait(8000)) throw new IOException("sin respuesta de " + ip);
            });
        }

        private void Run(Action connect)
        {
            Spawn(delegate
            {
                connect();
                client.NoDelay = true;
                var stream = client.GetStream();
                Connected = true;
                Spawn(delegate
                {
                    foreach (var frame in outbox.GetConsumingEnumerable())
                    {
                        stream.Write(BitConverter.GetBytes(frame.Length), 0, 4);
                        stream.Write(frame, 0, frame.Length);
                    }
                    client.Client.Shutdown(SocketShutdown.Send); // closing: the last words are out
                });
                var header = new byte[4];
                while (true)
                {
                    ReadExactly(stream, header);
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > MaxFrame) throw new IOException("datos inválidos");
                    var frame = new byte[length];
                    ReadExactly(stream, frame);
                    inbox.Enqueue(frame);
                }
            });
        }

        private void Spawn(Action body)
        {
            var thread = new Thread(delegate()
            {
                try { body(); }
                catch (Exception e)
                {
                    if (!closing && Closed == null) Closed = "Conexión perdida: " + e.GetBaseException().Message;
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private static void ReadExactly(Stream stream, byte[] buffer)
        {
            for (int read = 0; read < buffer.Length;)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0) throw new IOException("el otro jugador se desconectó");
                read += n;
            }
        }

        public override void Send(byte[] data, bool reliable)
        {
            if (!outbox.IsAddingCompleted) outbox.Add(data);
        }

        public override bool Receive(out byte[] data) { return inbox.TryDequeue(out data); }

        public override void Close()
        {
            closing = true;
            Connected = false;
            outbox.CompleteAdding();
            // A moment for the last message to leave.
            Spawn(delegate { Thread.Sleep(500); if (client != null) client.Close(); });
        }
    }

    public class TcpRoom : Room
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Any, TcpLink.Port);
        private volatile bool closing;

        public TcpRoom()
        {
            listener.Start();
            var thread = new Thread(delegate()
            {
                try { while (true) arrivals.Enqueue(new TcpLink(listener.AcceptTcpClient())); }
                catch (Exception e) { if (!closing) Closed = "No se pueden recibir más jugadores: " + e.Message; }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        public override void Close()
        {
            closing = true;
            listener.Stop();
        }
    }

    /// <summary>Steam: SteamNetworkingMessages (relayed) with one member of the lobby.</summary>
    public class SteamLink : Link
    {
        public const int Channel = 0;
        private const int FlagUnreliableNoNagle = 1;
        private const int FlagReliableNoNagle = 9;

        public readonly CSteamID Peer;
        public readonly Queue<byte[]> Inbox = new Queue<byte[]>();

        public SteamLink(CSteamID peer)
        {
            Peer = peer;
            Connected = true;
        }

        public override void Send(byte[] data, bool reliable)
        {
            if (!Connected) return;
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(Peer);
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                EResult result = SteamNetworkingMessages.SendMessageToUser(ref identity, pin.AddrOfPinnedObject(), (uint)data.Length,
                    reliable ? FlagReliableNoNagle : FlagUnreliableNoNagle, Channel);
                if (reliable && result != EResult.k_EResultOK) Closed = "Steam no pudo enviar datos (" + result + ")";
            }
            finally { pin.Free(); }
        }

        public override bool Receive(out byte[] data)
        {
            data = Inbox.Count > 0 ? Inbox.Dequeue() : null;
            return data != null;
        }

        public override void Close()
        {
            if (Closed == null) Closed = "";
            if (Connected)
            {
                var identity = new SteamNetworkingIdentity();
                identity.SetSteamID(Peer);
                SteamNetworkingMessages.CloseSessionWithUser(ref identity);
            }
            Connected = false;
        }
    }

    /// <summary>A friends-only lobby for the invitations. The host links to every member, a guest only to the host.</summary>
    public class SteamRoom : Room
    {
        private readonly bool host;
        private readonly IntPtr[] pointers = new IntPtr[64];
        private readonly Dictionary<CSteamID, SteamLink> links = new Dictionary<CSteamID, SteamLink>();
        private readonly List<IDisposable> callbacks = new List<IDisposable>();
        private CSteamID lobby;
        private CallResult<LobbyCreated_t> created;
        private CallResult<LobbyEnter_t> entered;

        public bool HasLobby { get { return lobby.IsValid(); } }

        private SteamRoom(bool host)
        {
            this.host = host;
            callbacks.Add(Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest));
            callbacks.Add(Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnSessionFailed));
            callbacks.Add(Callback<LobbyChatUpdate_t>.Create(OnLobbyUpdate));
        }

        public static SteamRoom Host()
        {
            var room = new SteamRoom(true);
            room.created = CallResult<LobbyCreated_t>.Create(room.OnLobbyCreated);
            room.created.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, MaxPlayers));
            return room;
        }

        public static SteamRoom Join(CSteamID lobby)
        {
            var room = new SteamRoom(false);
            room.entered = CallResult<LobbyEnter_t>.Create(room.OnLobbyEntered);
            room.entered.Set(SteamMatchmaking.JoinLobby(lobby));
            return room;
        }

        public void Invite()
        {
            if (HasLobby) SteamFriends.ActivateGameOverlayInviteDialog(lobby);
        }

        private SteamLink Connect(CSteamID who)
        {
            var link = new SteamLink(who);
            links[who] = link;
            arrivals.Enqueue(link);
            return link;
        }

        private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                Closed = "Steam no pudo crear la sala (" + result.m_eResult + ")";
                return;
            }
            lobby = new CSteamID(result.m_ulSteamIDLobby);
            if (Closed != null) SteamMatchmaking.LeaveLobby(lobby);
            else
            {
                SteamMatchmaking.SetLobbyData(lobby, "mod", Plugin.Version);
                SteamMatchmaking.SetLobbyData(lobby, "game", GameManager.BuildSettings.Version.ToString());
                Coop.Instance.SetStatus("Sala lista. Invitá a tus compañeros (hasta " + MaxPlayers + " jugadores)");
                Invite();
            }
        }

        private void OnLobbyEntered(LobbyEnter_t result, bool ioFailure)
        {
            if (ioFailure || result.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                Closed = "No se pudo entrar a la sala de Steam (llena o cerrada)";
                return;
            }
            lobby = new CSteamID(result.m_ulSteamIDLobby);
            if (Closed != null) { SteamMatchmaking.LeaveLobby(lobby); return; }
            CSteamID owner = SteamMatchmaking.GetLobbyOwner(lobby);
            // Known before anything is loaded
            string problem = Coop.VersionProblem(SteamFriends.GetFriendPersonaName(owner), SteamMatchmaking.GetLobbyData(lobby, "mod"), SteamMatchmaking.GetLobbyData(lobby, "game"));
            if (problem != null) { Closed = problem; return; }
            Connect(owner);
        }

        private void OnLobbyUpdate(LobbyChatUpdate_t update)
        {
            if (update.m_ulSteamIDLobby != lobby.m_SteamID) return;
            bool joined = (update.m_rgfChatMemberStateChange & (uint)EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0;
            var who = new CSteamID(update.m_ulSteamIDUserChanged);
            SteamLink link;
            bool linked = links.TryGetValue(who, out link) && link.Closed == null;
            if (joined && host && !linked) Connect(who);
            else if (!joined && linked)
            {
                link.Left = true;
                link.Closed = "salió de la sala";
                links.Remove(who);
            }
        }

        // Only the people in our own lobby may talk to us.
        private bool IsMember(CSteamID who)
        {
            if (!HasLobby) return false;
            for (int i = 0; i < SteamMatchmaking.GetNumLobbyMembers(lobby); i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == who) return true;
            return false;
        }

        private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
        {
            if (IsMember(request.m_identityRemote.GetSteamID())) SteamNetworkingMessages.AcceptSessionWithUser(ref request.m_identityRemote);
        }

        private void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t failed)
        {
            SteamLink link;
            if (links.TryGetValue(failed.m_info.m_identityRemote.GetSteamID(), out link)) link.Closed = "se cortó la conexión de Steam";
        }

        public override void Tick()
        {
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(SteamLink.Channel, pointers, pointers.Length);
            for (int i = 0; i < count; i++)
            {
                var message = SteamNetworkingMessage_t.FromIntPtr(pointers[i]);
                CSteamID from = message.m_identityPeer.GetSteamID();
                if (message.m_cbSize > 0)
                {
                    var data = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, data, 0, data.Length);
                    SteamLink link;
                    bool known = links.TryGetValue(from, out link);
                    // Somebody new, or back after a cut, greeting ahead of the lobby's own notice
                    if (host && (!known || link.Closed != null && data[0] == 0) && IsMember(from)) link = Connect(from);
                    if (link != null) link.Inbox.Enqueue(data);
                }
                SteamNetworkingMessage_t.Release(pointers[i]);
            }
        }

        public override void Close()
        {
            if (Closed == null) Closed = "";
            foreach (SteamLink link in links.Values) link.Close();
            if (HasLobby) SteamMatchmaking.LeaveLobby(lobby);
            foreach (var callback in callbacks) callback.Dispose();
        }
    }
}

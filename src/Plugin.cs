using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace MinishootCoop
{
    [BepInPlugin("gotto.minishoot.coop", "Minishoot Coop", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Version = "0.6.2";

        public static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            new Harmony("gotto.minishoot.coop").PatchAll();
            // The game destroys BepInEx's own object while loading, so the mod lives in a hidden one.
            var home = new GameObject("MinishootCoop") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(home);
            home.AddComponent<Coop>();
            home.AddComponent<Menu>().Bind(Config);
            home.AddComponent<Hud>();
            // Pausing with the window would freeze the other player's connection.
            Application.runInBackground = true;
            Log.LogInfo("Minishoot Coop " + Version + " listo");
        }

        private void OnDestroy() { Log.LogInfo("El juego destruyó el objeto de BepInEx (esperado)"); }
    }

    public class Menu : MonoBehaviour
    {
        private ConfigEntry<Key> menuKey;
        private static ConfigEntry<Key> teleportKey;
        private ConfigEntry<Key> pingKey, talkKey, scoreKey;
        private static ConfigEntry<int> look, trail, hat;
        private static ConfigEntry<Key> watchKey;
        private ConfigEntry<string> lastIp;
        private static ConfigEntry<string> nickname;
        private static ConfigEntry<float> enemyHealth;
        private static ConfigEntry<bool> autoHealth;
        private static readonly float[] HealthOptions = { 1f, 1.5f, 2f, 3f, 4f };
        private Callback<GameLobbyJoinRequested_t> joinRequested;
        private bool steamReady;
        private bool menuOpen;
        public const float NewsSeconds = 5f;
        public class News { public string Text; public Color Color; public float Born; }
        private static readonly List<News> news = new List<News>();
        private Keyboard keyboard;
        private BaseInputModule gameUi;
        private GameState openedIn;
        private Action pending;

        public void Bind(ConfigFile config)
        {
            Instance = this;
            menuKey = config.Bind("Teclas", "Menu", Key.F8, "Abre el menú de coop");
            teleportKey = config.Bind("Teclas", "IrConCompanero", Key.F9, "Te lleva junto a otro jugador; cada vez, al siguiente");
            pingKey = config.Bind("Teclas", "Senal", Key.G, "Marca un lugar para todos, donde apunta el mouse (también con la rueda del mouse)");
            talkKey = config.Bind("Teclas", "Frases", Key.V, "Abre las frases; otra vez, los emotes. Se eligen con los números");
            scoreKey = config.Bind("Teclas", "Resumen", Key.F7, "Muestra el resumen de la sesión");
            look = config.Bind("Partida", "ColorNave", -1, new ConfigDescription("Color de tu nave, de 0 a 7; -1: uno distinto para cada jugador", new AcceptableValueRange<int>(-1, Peer.Colors.Length - 1)));
            trail = config.Bind("Partida", "Estela", 0, new ConfigDescription("Color de tu estela, de 1 a 8; 0: sin estela", new AcceptableValueRange<int>(0, Peer.Colors.Length)));
            hat = config.Bind("Partida", "Sombrero", 0, new ConfigDescription("0: ninguno; 1: " + string.Join(", ", Hats.Names.Select((n, i) => (i == 0 ? "" : i + 1 + ": ") + n).ToArray()), new AcceptableValueRange<int>(0, Hats.Names.Length)));
            watchKey = config.Bind("Teclas", "Mirar", Key.Tab, "Mientras estás caído, mira a los demás jugadores");
            nickname = config.Bind("Partida", "Nombre", "", "Cómo te ven los demás; vacío: tu nombre de Steam");
            Profile.LocalId = config.Bind("Partida", "Jugador", Guid.NewGuid().ToString("N"),
                "Identifica tu progreso en las partidas de otros cuando Steam no está conectado").Value;
            enemyHealth = config.Bind("Partida", "VidaEnemigos", 2f, new ConfigDescription(
                "Por cuánto se multiplica la vida de enemigos y jefes en coop, con VidaAutomatica apagada. Vale la del host", new AcceptableValueRange<float>(0.5f, 10f)));
            autoHealth = config.Bind("Partida", "VidaAutomatica", true, "La vida de enemigos y jefes sube sola según cuántos jueguen: x2 con 2, x2.75 con 3, x3.5 con 4");
            lastIp = config.Bind("LAN", "UltimaIP", "192.168.0.", "Última IP usada para unirse");
        }

        /// <summary>The colour chosen for this player's ship, or -1.</summary>
        public static int Look { get { return look.Value; } set { look.Value = value; } }

        /// <summary>The name chosen by this player, or nothing.</summary>
        public static string Nickname { get { return nickname.Value.Trim(); } }

        public static int Trail { get { return trail.Value; } set { trail.Value = value; } }
        public static int Hat { get { return hat.Value; } set { hat.Value = value; } }
        public static string WatchKey { get { return watchKey.Value.ToString(); } }

        public static string GiveUpKey { get { return teleportKey.Value.ToString(); } }

        /// <summary>This player's choice; in a game, the host's counts.</summary>
        public static float EnemyHealth { get { return autoHealth.Value ? HealthFor(Coop.Players) : enemyHealth.Value; } }

        /// <summary>A little less than one share each: they are not always together.</summary>
        public static float HealthFor(int players) { return players < 2 ? 2f : 2f + 0.75f * (players - 2); }

        public static void NextHealth()
        {
            // Automatic, then each option, and around again
            int next = autoHealth.Value ? 0 : Array.FindIndex(HealthOptions, h => h > enemyHealth.Value);
            autoHealth.Value = next < 0;
            if (next >= 0) enemyHealth.Value = HealthOptions[next];
            Coop.Instance.SendHealth();
        }

        private void Update()
        {
            Meter.Tick();
            if (!steamReady && SteamManager.Instance != null && SteamManager.Initialized)
            {
                steamReady = true;
                joinRequested = Callback<GameLobbyJoinRequested_t>.Create(delegate(GameLobbyJoinRequested_t request)
                {
                    Coop.Instance.JoinSteam(request.m_steamIDLobby);
                });
                // Accepting an invitation with the game closed launches it with "+connect_lobby <id>".
                string[] args = Environment.GetCommandLineArgs();
                int at = Array.IndexOf(args, "+connect_lobby");
                ulong lobby;
                if (at >= 0 && at + 1 < args.Length && ulong.TryParse(args[at + 1], out lobby))
                    Coop.Instance.JoinSteam(new CSteamID(lobby));
            }
            if (pending != null)
            {
                Action action = pending;
                pending = null;
                action();
            }
            if (Keyboard.current != null || Gamepad.current != null) Talk.Tick(pingKey.Value, talkKey.Value);
            Clicked = MouseHelper.ClickedLeft;
            // Once a game starts or ends there is nothing to choose here
            if (menuOpen && GameManager.State != openedIn) SetOpen(false);
            if (Keyboard.current == null) return;
            if (keyboard != Keyboard.current)
            {
                keyboard = Keyboard.current;
                keyboard.onTextInput += Type;
            }
            if (keyboard[menuKey.Value].wasPressedThisFrame) SetOpen(!menuOpen);
            if (keyboard[teleportKey.Value].wasPressedThisFrame) Coop.Instance.TeleportToPartner();
            if (keyboard[watchKey.Value].wasPressedThisFrame) Ghost.WatchNext();
            if (keyboard[scoreKey.Value].wasPressedThisFrame && Score.Any) Score.Toggle();
            bool escape = keyboard.escapeKey.wasPressedThisFrame;
            if (TypingName && (!Editing || escape || keyboard.enterKey.wasPressedThisFrame)) TypingName = false;
            else if (menuOpen && escape) SetOpen(false);
            if (Editing && keyboard.ctrlKey.isPressed && keyboard.vKey.wasPressedThisFrame)
                foreach (char c in GUIUtility.systemCopyBuffer.Trim()) Type(c);
        }

        private bool Editing { get { return menuOpen && (TypingName || !Coop.Instance.HasSession); } }

        private void Type(char c)
        {
            if (!Editing) return;
            if (TypingName)
            {
                string name = nickname.Value;
                if (c == '\b') nickname.Value = name.Length > 0 ? name.Substring(0, name.Length - 1) : name;
                else if (name.Length < 20 && !char.IsControl(c)) nickname.Value = name + c;
                return;
            }
            string ip = lastIp.Value;
            if (c == '\b') lastIp.Value = ip.Length > 0 ? ip.Substring(0, ip.Length - 1) : ip;
            else if (ip.Length < 45 && (char.IsLetterOrDigit(c) || c == '.' || c == ':' || c == '-')) lastIp.Value = ip + c;
        }

        private void SetOpen(bool open)
        {
            if (menuOpen == open) return;
            menuOpen = open;
            TypingName = false;
            openedIn = GameManager.State;
            // Letters are for the name and the address, and clicks for the menu: the ship must not move or shoot
            if (PlayerInputs.Controls != null) { if (open) PlayerInputs.Controls.Disable(); else PlayerInputs.Controls.Enable(); }
            // Keep clicks on our menu from also pressing the game's buttons behind it.
            if (open && EventSystem.current != null) gameUi = EventSystem.current.currentInputModule;
            if (gameUi != null) gameUi.enabled = !open;
        }

        // ---------------------------------------------------------------- what the menu shows and does (drawn in MenuView)

        public static Menu Instance;
        public bool IsOpen { get { return menuOpen; } }
        public bool SteamReady { get { return steamReady; } }
        private bool typingName;

        /// <summary>The others learn the new name when it is finished.</summary>
        public bool TypingName
        {
            get { return typingName; }
            set
            {
                bool finished = typingName && !value;
                typingName = value;
                if (finished) Coop.Instance.TellName();
            }
        }
        public bool Clicked { get; private set; }
        public string Address { get { return lastIp.Value; } }
        public string LocalIps { get; private set; }
        public string NameShown { get { return TypingName ? nickname.Value : Coop.MyName == "" ? "Compañero" : Coop.MyName; } }
        public static string OpenKey { get { return Instance.menuKey.Value.ToString(); } }
        public static bool AutoHealth { get { return autoHealth.Value; } }

        /// <summary>On the next frame, out of the drawing.</summary>
        public void Do(Action action) { pending = action; Clicked = false; }

        public void Toggle() { SetOpen(!menuOpen); }
        public void ShowScore() { SetOpen(false); Score.Toggle(); }
        public void JoinLan() { Coop.Instance.JoinLan(lastIp.Value.Trim()); }
        public void HostLan() { LocalIps = FindLocalIps(); Coop.Instance.HostLan(); }

        /// <summary>Shows a line for a few seconds at the top of the screen.</summary>
        public static void Notify(string text)
        {
            Plugin.Log.LogInfo("Aviso: " + text);
            news.Add(new News { Text = text, Color = Coop.Sender != null ? Coop.Sender.Color : Coop.MyColor, Born = Time.unscaledTime });
        }

        public static List<News> Recent()
        {
            news.RemoveAll(n => Time.unscaledTime > n.Born + NewsSeconds);
            return news;
        }

        private static string FindLocalIps()
        {
            try
            {
                return string.Join(", ", Dns.GetHostAddresses(Dns.GetHostName())
                    .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                    .Select(ip => ip.ToString()).ToArray());
            }
            catch (SocketException) { return "(no se pudo averiguar)"; }
        }
    }
}

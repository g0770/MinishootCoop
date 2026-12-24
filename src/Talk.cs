using System.Collections.Generic;
using System.Linq;
using DG.Tweening;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MinishootCoop
{
    /// <summary>Talking without a chat: marks on the world, ready-made phrases and the ship's own emotes.</summary>
    public static class Talk
    {
        public class Mark { public string Location; public Vector2 Pos; public Color Color; public string Name; public float Born; }
        public class Speech { public string Text; public float Until; }

        public static readonly string[] Phrases =
        {
            "¡Vení!", "¡Ayuda!", "¡Cuidado!", "Esperame", "Vamos", "Mirá esto", "Dale vos", "Gracias", "¡Bien ahí!", "Perdón"
        };
        private static readonly KeyValuePair<string, Emotes>[] faces =
        {
            Face("Hola", Emotes.Greet), Face("Feliz", Emotes.Happy), Face("Fiesta", Emotes.HappyPlus), Face("Emoción", Emotes.Excited), Face("Dale", Emotes.Ok),
            Face("¿Eh?", Emotes.Question), Face("Sorpresa", Emotes.Surprised), Face("Enojo", Emotes.Angry), Face("Vergüenza", Emotes.Shameful), Face("Cansancio", Emotes.Tired)
        };
        private static readonly string[] faceNames = faces.Select(f => f.Key).ToArray();

        public const float MarkSeconds = 8f;
        private const float SpeechSeconds = 4f;
        private const float OpenSeconds = 6f;
        private const float MinGap = 0.4f;

        /// <summary>One mark per player: a new one replaces the last.</summary>
        public static readonly Dictionary<byte, Mark> Marks = new Dictionary<byte, Mark>();
        public static readonly Dictionary<byte, Speech> Speeches = new Dictionary<byte, Speech>();

        // The list on screen: 0 none, 1 phrases, 2 emotes
        private static int page;
        private static float openUntil, nextAllowed;
        public static int Selected { get; private set; }

        public static string[] Options { get { return page == 0 ? null : page == 1 ? Phrases : faceNames; } }
        public static bool ShowingFaces { get { return page == 2; } }

        private static KeyValuePair<string, Emotes> Face(string name, Emotes emote) { return new KeyValuePair<string, Emotes>(name, emote); }

        public static void Reset() { Marks.Clear(); Speeches.Clear(); page = 0; }

        // ---------------------------------------------------------------- keys

        public static void Tick(Key pingKey, Key talkKey)
        {
            foreach (byte old in Marks.Where(m => Time.unscaledTime > m.Value.Born + MarkSeconds).Select(m => m.Key).ToArray()) Marks.Remove(old);
            foreach (byte old in Speeches.Where(s => Time.unscaledTime > s.Value.Until).Select(s => s.Key).ToArray()) Speeches.Remove(old);
            if (page != 0 && Time.unscaledTime > openUntil) page = 0;
            if (!Coop.Sharing || PauseManager.IsPaused || Player.Instance == null || Menu.Instance.IsOpen) { page = 0; return; }

            Keyboard keys = Keyboard.current;
            Mouse mouse = Mouse.current;
            Gamepad pad = Gamepad.current;
            if (keys != null && keys[talkKey].wasPressedThisFrame || pad != null && pad.dpad.up.wasPressedThisFrame) Turn();
            else if (page == 0)
            {
                if (keys != null && keys[pingKey].wasPressedThisFrame || mouse != null && mouse.middleButton.wasPressedThisFrame) Ping(MouseHelper.ScreenPosition2D(CameraManager.Camera));
                // Without a mouse, what is ahead of the ship
                else if (pad != null && pad.dpad.down.wasPressedThisFrame) Ping(Player.Position + Player.Instance.transform.up * 5f);
            }
            else
            {
                if (keys != null)
                    for (int i = 0; i < Options.Length; i++)
                        if (keys[Key.Digit1 + i].wasPressedThisFrame) { Choose(i); return; } // Digit0 comes after Digit9
                if (pad == null) return;
                if (pad.dpad.right.wasPressedThisFrame) Move(1);
                if (pad.dpad.left.wasPressedThisFrame) Move(-1);
                if (pad.dpad.down.wasPressedThisFrame) Choose(Selected);
            }
        }

        private static void Turn()
        {
            page = (page + 1) % 3;
            Selected = 0;
            openUntil = Time.unscaledTime + OpenSeconds;
        }

        private static void Move(int step)
        {
            Selected = (Selected + step + Options.Length) % Options.Length;
            openUntil = Time.unscaledTime + OpenSeconds;
        }

        private static bool TooSoon()
        {
            if (Time.unscaledTime < nextAllowed) return true;
            nextAllowed = Time.unscaledTime + MinGap;
            return false;
        }

        public static void Choose(int option)
        {
            bool face = page == 2;
            page = 0;
            if (TooSoon()) return;
            if (face)
            {
                if (Player.Instance.Active && !Ghost.Down) Player.Emote.Play(faces[option].Value);
                return;
            }
            Say(Coop.Me, Phrases[option]);
            Coop.Instance.Send(true, Msg.Say, w => w.Write((byte)option));
        }

        public static void Ping(Vector2 at)
        {
            if (TooSoon()) return;
            Put(Coop.Me, "", Coop.MyColor, LocationManager.Current.Id, at);
            Coop.Instance.Send(true, Msg.Ping, w => { w.Write(at.x); w.Write(at.y); });
        }

        // ---------------------------------------------------------------- what happens on every machine

        private static void Say(byte who, string text)
        {
            Speeches[who] = new Speech { Text = text, Until = Time.unscaledTime + SpeechSeconds };
            Sounds.Play(Sfx.TypingA);
        }

        private static void Put(byte who, string name, Color color, string location, Vector2 at)
        {
            Marks[who] = new Mark { Location = location, Pos = at, Color = color, Name = name, Born = Time.unscaledTime };
            Sounds.Play(Sfx.MapMarkerScanned);
        }

        public static void OnSay(byte option)
        {
            if (option >= Phrases.Length || !GameManager.InGame) return;
            Say(Coop.Sender.Id, Phrases[option]);
            if (!Coop.Sender.Here) Menu.Notify(Coop.Sender.Name + ": " + Phrases[option]);
        }

        public static void OnPing(Vector2 at)
        {
            Peer who = Coop.Sender;
            if (!GameManager.InGame) return;
            Put(who.Id, who.Name, who.Color, who.Location, at);
            if (!who.Here) Menu.Notify(who.Name + " marcó un lugar en otro mapa");
        }

        public static void OnEmote(byte emote)
        {
            if (!Coop.Sender.Here || !Coop.Sender.Ship.Visible) return;
            Coop.Sender.Ship.Squish();
            Sfx sound;
            if (System.Enum.TryParse("PlayerEmote" + (Emotes)emote, out sound)) Sounds.Play3D(sound, Coop.Sender.Ship.Body);
        }

        /// <summary>The avatar already copies turns and sparks; the sound and the squeeze go apart. Both keys end here.</summary>
        [HarmonyPatch(typeof(PlayerEmote), "PlayEmote")]
        static class Emoted
        {
            static void Postfix(Emotes emote) { if (Coop.Sharing) Coop.Instance.Send(true, Msg.Emote, w => w.Write((byte)emote)); }
        }
    }
}

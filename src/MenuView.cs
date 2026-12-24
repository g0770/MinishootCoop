using System;
using TMPro;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>The coop menu, made of the buttons of the game's own menus. What it does is in Menu.</summary>
    public partial class Hud
    {
        private static readonly Color Gold = new Color(1f, 0.72f, 0.28f);
        private const float MenuWidth = 900f, Inner = 800f;
        private Vector2 mouse;

        private void DrawMenu()
        {
            Menu menu = Menu.Instance;
            mouse = Vector2.Scale(Canvas.worldCamera.ScreenToViewportPoint(MouseHelper.Position), screen);
            if (!menu.IsOpen)
            {
                if (GameManager.State == GameState.Title) Button(Menu.OpenKey + "  Jugar en coop", new Vector2(230f, 70f), new Vector2(360f, 64f), menu.Toggle);
                return;
            }
            Coop coop = Coop.Instance;
            bool inside = coop.HasSession;
            float height = inside ? 704f + 72f * (Coop.Peers.Count + 1) : 879f;
            float x = screen.x / 2f, y = screen.y / 2f + height / 2f;
            Picture(Art("SquareWhite"), screen / 2f, screen, new Color(0.06f, 0.02f, 0.01f, 0.6f));
            Panel(screen / 2f, new Vector2(MenuWidth, height), Gold);

            y -= 62f;
            float half = Write("JUGAR EN COOP", new Vector2(x, y), 56f, Color.white) / 2f + 50f;
            Inked(ShipIcon, new Vector2(x - half, y), new Vector2(44f, 41f), Coop.MyColor);
            Inked(ShipIcon, new Vector2(x + half, y), new Vector2(44f, 41f), Coop.MyColor);
            Write("v" + Plugin.Version, new Vector2(x + MenuWidth / 2f - 26f, y + 30f), 18f, Gold, TextAlignmentOptions.Right);
            Line(y -= 52f);

            if (inside) y = DrawPlayers(x, y);
            else
            {
                Write("Tu nombre", new Vector2(x - Inner / 2f, y -= 52f), 28f, Gold, TextAlignmentOptions.Left);
                Field(menu.NameShown, menu.TypingName, new Vector2(x + 110f, y), new Vector2(580f, 56f), delegate { menu.TypingName = true; });
            }
            DrawColors(x, y -= 76f);
            DrawTrails(x, y -= 72f);
            DrawHats(x, y -= 72f);
            Line(y -= 50f);

            if (inside)
            {
                y -= 60f;
                bool invite = coop.CanInvite;
                if (invite) Button("Invitar", new Vector2(x - 270f, y), new Vector2(255f, 68f), coop.Invite);
                Button("Resumen", new Vector2(invite ? x : x - 202f, y), new Vector2(invite ? 255f : 390f, 68f), menu.ShowScore);
                Button("Salir del coop", new Vector2(invite ? x + 270f : x + 202f, y), new Vector2(invite ? 255f : 390f, 68f), delegate { coop.Leave("Saliste del coop"); });
            }
            else
            {
                y -= 66f;
                Button("Invitar por Steam", new Vector2(x - 202f, y), new Vector2(390f, 78f), coop.HostSteam, menu.SteamReady);
                Button("Crear en LAN", new Vector2(x + 202f, y), new Vector2(390f, 78f), menu.HostLan);
                y -= 90f;
                Field("IP " + menu.Address, !menu.TypingName, new Vector2(x - 202f, y), new Vector2(390f, 56f), delegate { menu.TypingName = false; });
                Button("Unirse por LAN", new Vector2(x + 202f, y), new Vector2(390f, 64f), menu.JoinLan);
            }
            y -= 82f;
            string health = "Vida de enemigos  x" + (inside ? Coop.EnemyHealth : Menu.EnemyHealth).ToString("0.##");
            if (inside && !coop.IsHost) Write(health + "  (la elige el host)", new Vector2(x, y), 26f, Cream);
            else Button(health + (Menu.AutoHealth ? "  (automática)" : ""), new Vector2(x, y), new Vector2(Inner, 60f), Menu.NextHealth);

            Line(y -= 48f);
            string status = !inside && !menu.SteamReady && Time.unscaledTime > coop.StatusUntil ? "Steam no está conectado: solo LAN" : coop.Status;
            if (inside && coop.IsLanHost) status = "Tu IP: " + menu.LocalIps;
            Fit(status, new Vector2(x, y -= 32f), 24f, Cream, Inner);
            Button("Cerrar", new Vector2(x, y - 58f), new Vector2(260f, 58f), menu.Toggle);
            // The game's cursor is drawn below the menu
            Picture(Art("Cursor2"), mouse, new Vector2(48f, 48f), Color.white);
        }

        private float DrawPlayers(float x, float y)
        {
            float left = x - Inner / 2f;
            y -= 50f;
            Inked(ShipIcon, new Vector2(left + 24f, y), new Vector2(36f, 34f), Coop.MyColor);
            Menu menu = Menu.Instance;
            Field(menu.NameShown, menu.TypingName, new Vector2(left + 62f + 230f, y), new Vector2(460f, 54f), delegate { menu.TypingName = !menu.TypingName; });
            Write(Coop.Instance.IsHost ? "vos, host" : "vos", new Vector2(x + Inner / 2f - 95f, y), 26f, Coop.MyColor);
            foreach (Peer p in Coop.Peers)
            {
                Peer to = p;
                y -= 72f;
                Inked(ShipIcon, new Vector2(left + 24f, y), new Vector2(36f, 34f), p.Color);
                Write(p.Name + (p.Id == 0 ? ", host" : ""), new Vector2(left + 62f, y), 30f, p.Color, TextAlignmentOptions.Left);
                if (p.Alive) Button("Ir", new Vector2(x + Inner / 2f - 95f, y), new Vector2(190f, 54f), delegate { Coop.Instance.TeleportTo(to); });
                else Write("cargando...", new Vector2(x + Inner / 2f - 95f, y), 24f, Cream);
            }
            return y;
        }

        /// <summary>One ship of each colour to pick from; the first is a different one for each player.</summary>
        private void DrawColors(float x, float y)
        {
            Write("Tu nave", new Vector2(x - Inner / 2f, y), 28f, Gold, TextAlignmentOptions.Left);
            for (int i = -1; i < Peer.Colors.Length; i++)
            {
                int look = i;
                var at = new Vector2(x - 140f + (i + 1) * 65f, y);
                if (i < 0) at.x -= 12f;
                var size = new Vector2(i < 0 ? 76f : 58f, 54f);
                bool over = Over(at, size);
                if (Menu.Look == i || over) Picture(Edge, at, size, Menu.Look == i ? Color.white : Gold);
                if (i < 0) Write("Auto", at, 24f, Cream);
                else Inked(ShipIcon, at, new Vector2(34f, 32f), Peer.Colors[i], 0f, 4f);
                if (over) Click(delegate { Menu.Look = look; });
            }
        }

        private void DrawTrails(float x, float y)
        {
            Write("Estela", new Vector2(x - Inner / 2f, y), 28f, Gold, TextAlignmentOptions.Left);
            for (int i = 0; i <= Peer.Colors.Length; i++)
            {
                int trail = i;
                Vector2 at;
                if (!Choice(x, y, i, Menu.Trail == i, delegate { Menu.Trail = trail; }, out at)) continue;
                // A little trail that thins out
                Color c = Peer.Colors[i - 1];
                Inked(Box, at + new Vector2(12f, 0f), new Vector2(18f, 18f), c, 0f, 4f);
                c.a = 0.6f;
                Picture(Box, at + new Vector2(-5f, 0f), new Vector2(12f, 12f), c);
                c.a = 0.3f;
                Picture(Box, at + new Vector2(-17f, 0f), new Vector2(8f, 8f), c);
            }
        }

        private void DrawHats(float x, float y)
        {
            Write("Sombrero", new Vector2(x - Inner / 2f, y), 28f, Gold, TextAlignmentOptions.Left);
            for (int i = 0; i <= Hats.Names.Length; i++)
            {
                int hat = i;
                Vector2 at;
                if (Choice(x, y, i, Menu.Hat == i, delegate { Menu.Hat = hat; }, out at)) Picture(Hats.Get(i - 1), at, new Vector2(50f, 50f), Color.white);
            }
        }

        /// <summary>One of a row of choices, the first of them nothing at all; false when it is that one.</summary>
        private bool Choice(float x, float y, int index, bool chosen, Action pick, out Vector2 at)
        {
            at = new Vector2(x - 140f + index * 65f - (index == 0 ? 12f : 0f), y);
            var size = new Vector2(index == 0 ? 76f : 58f, 54f);
            bool over = Over(at, size);
            if (chosen || over) Picture(Edge, at, size, chosen ? Color.white : Gold);
            if (over) Click(pick);
            if (index == 0) Write("No", at, 24f, Cream);
            return index > 0;
        }

        // ---------------------------------------------------------------- pieces

        private bool Over(Vector2 at, Vector2 size) { return Mathf.Abs(mouse.x - at.x) < size.x / 2f && Mathf.Abs(mouse.y - at.y) < size.y / 2f; }

        private void Click(Action action) { if (Menu.Instance.Clicked) Menu.Instance.Do(action); }

        private void Line(float y) { Picture(Art("SquareWhite"), new Vector2(screen.x / 2f, y), new Vector2(Inner, 2f), new Color(Gold.r, Gold.g, Gold.b, 0.45f)); }

        private void Button(string text, Vector2 at, Vector2 size, Action action, bool enabled = true)
        {
            bool over = enabled && Over(at, size);
            // The same three pieces, in the same places, as in the game's menus
            Picture(Art("BtnRectShadow"), at + Vector2.down * 5f, size + new Vector2(0f, 10f), Color.white);
            Picture(Art("BtnRect"), at, size, enabled ? Color.white : new Color(0.6f, 0.55f, 0.5f));
            if (over) Picture(Art("BtnRectOutlineWhite"), at + Vector2.down * 6f, size + new Vector2(14f, 27f), Color.white);
            Fit(text.ToUpper(), at, 30f, enabled ? Color.white : new Color(1f, 1f, 1f, 0.5f), size.x - 40f);
            if (over) Click(action);
        }

        private void Field(string text, bool typing, Vector2 at, Vector2 size, Action action)
        {
            Inked(Box, at, size, typing ? Color.white : Gold, 0f, 4f);
            Picture(Box, at, size - new Vector2(6f, 6f), Ink);
            Write(text + (typing && Time.unscaledTime % 1f < 0.5f ? "_" : ""), new Vector2(at.x - size.x / 2f + 22f, at.y), 28f, Cream, TextAlignmentOptions.Left, false);
            if (Over(at, size)) Click(action);
        }

        /// <summary>Smaller letters when it would not fit.</summary>
        private void Fit(string words, Vector2 at, float size, Color color, float width)
        {
            float w = Write(words, at, size, color);
            if (w > width) texts[usedTexts - 1].fontSize = size * width / w;
        }
    }
}

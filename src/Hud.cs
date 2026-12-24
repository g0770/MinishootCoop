using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MinishootCoop
{
    /// <summary>
    /// Everything the mod draws over the game, with the game's own font and pictures. Nothing here keeps state of its own: each frame
    /// asks for the pictures and texts it needs, and the ones left over are switched off.
    /// </summary>
    public partial class Hud : MonoBehaviour
    {
        // The dark line around everything the game draws, and what is inside its darker frames
        public static readonly Color Ink = new Color(0.149f, 0.031f, 0.016f);
        private static readonly Color Paper = new Color(0.27f, 0.1f, 0.04f, 0.94f);
        private static readonly Color Cream = new Color(1f, 0.97f, 0.88f);
        private static readonly Color Alert = new Color(1f, 0.45f, 0.4f);

        public static Hud Instance;
        public Canvas Canvas { get; private set; }

        private RectTransform under, over;
        private readonly List<Image> images = new List<Image>();
        private readonly List<TextMeshProUGUI> texts = new List<TextMeshProUGUI>();
        private int usedImages, usedTexts;
        private TMP_FontAsset font;
        private Material outlined, plain;
        private Vector2 screen; // the whole picture, in canvas units: the black bars are left out
        private float alpha = 1f;

        // ---------------------------------------------------------------- canvas

        private void Awake()
        {
            Instance = this;
            var go = new GameObject("CoopHud") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.layer = LayerMask.NameToLayer("UI"); // the only one the interface camera draws
            Canvas = go.AddComponent<Canvas>();
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            under = Layer("Images");
            over = Layer("Texts");
        }

        private RectTransform Layer(string name)
        {
            var rect = new GameObject(name).AddComponent<RectTransform>();
            rect.gameObject.layer = LayerMask.NameToLayer("UI");
            rect.SetParent(Canvas.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero; // positions count from the bottom left corner
            return rect;
        }

        /// <summary>A picture centred at a point, "size" tall and wide.</summary>
        private Image Picture(Sprite sprite, Vector2 at, Vector2 size, Color color, float angle = 0f)
        {
            if (usedImages == images.Count)
            {
                var made = new GameObject("Image").AddComponent<Image>();
                made.raycastTarget = false;
                made.gameObject.layer = under.gameObject.layer;
                made.rectTransform.SetParent(under, false);
                made.rectTransform.anchorMin = made.rectTransform.anchorMax = Vector2.zero;
                images.Add(made);
            }
            Image image = images[usedImages++];
            image.sprite = sprite;
            image.type = sprite.border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
            color.a *= alpha;
            image.color = color;
            image.rectTransform.anchoredPosition = at;
            image.rectTransform.sizeDelta = size;
            image.rectTransform.localEulerAngles = new Vector3(0f, 0f, angle);
            image.gameObject.SetActive(true);
            return image;
        }

        /// <summary>The same with the game's dark line around.</summary>
        private void Inked(Sprite sprite, Vector2 at, Vector2 size, Color color, float angle = 0f, float line = 5f)
        {
            Picture(sprite, at, size + new Vector2(line * 2f, line * 2f), Ink, angle);
            Picture(sprite, at, size, color, angle);
        }

        /// <summary>A line of text; returns how wide it is.</summary>
        private float Write(string words, Vector2 at, float size, Color color, TextAlignmentOptions align = TextAlignmentOptions.Center, bool line = true)
        {
            if (usedTexts == texts.Count)
            {
                var made = new GameObject("Text").AddComponent<TextMeshProUGUI>();
                made.raycastTarget = false;
                made.enableWordWrapping = false;
                made.richText = false;
                made.font = font;
                made.gameObject.layer = over.gameObject.layer;
                made.rectTransform.SetParent(over, false);
                made.rectTransform.anchorMin = made.rectTransform.anchorMax = Vector2.zero;
                made.rectTransform.sizeDelta = Vector2.zero;
                texts.Add(made);
            }
            TextMeshProUGUI text = texts[usedTexts++];
            text.gameObject.SetActive(true);
            text.text = words;
            Material look = line ? outlined : plain;
            if (text.fontSharedMaterial != look) text.fontSharedMaterial = look;
            text.fontSize = size;
            text.alignment = align;
            color.a *= alpha;
            text.color = color;
            text.rectTransform.anchoredPosition = at;
            return text.preferredWidth;
        }

        private void LateUpdate()
        {
            if (font == null && !FindFont()) return;
            usedImages = usedTexts = 0;
            alpha = 1f;
            screen = ((RectTransform)Canvas.transform).rect.size;
            Coop coop = Coop.Instance;
            bool playing = coop.Playing && GameManager.InGame && !PauseManager.IsPaused;
            bool menu = Menu.Instance.IsOpen;
            if (playing && !menu)
            {
                foreach (Talk.Mark mark in Talk.Marks.Values) DrawMark(mark);
                foreach (Peer p in Coop.Peers) if (p.Alive && p.Here) DrawPeer(p);
                Talk.Speech mine;
                if (Talk.Speeches.TryGetValue(Coop.Me, out mine)) Bubble(ToScreen(Player.Position) + Vector2.up * (Menu.Hat > 0 ? 126f : 92f), mine, Coop.MyColor);
                DrawCrew();
                DrawHint();
                DrawOptions();
            }
            if (!menu && coop.Playing && GameManager.InGame && UIManager.Map.IsOpen && UIManager.Map.gameObject.activeInHierarchy) DrawMap();
            if (Score.Visible && !menu) DrawScore();
            DrawMenu();
            DrawNews();
            for (int i = usedImages; i < images.Count; i++) images[i].gameObject.SetActive(false);
            for (int i = usedTexts; i < texts.Count; i++) texts[i].gameObject.SetActive(false);
        }

        // ---------------------------------------------------------------- the game's look

        private readonly Dictionary<string, Sprite> art = new Dictionary<string, Sprite>();
        private float nextSearch;

        private bool FindFont()
        {
            if (UIManager.HUD == null || UIManager.HUD.ItemViewHud == null) return false;
            Canvas game = UIManager.HUD.GetComponentsInParent<Canvas>(true).FirstOrDefault(); // it is switched off at the title
            // The figures of the crystals are written the way we want
            TMP_Text sample = UIManager.HUD.ItemViewHud.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.name == "Value");
            if (game == null || sample == null) return false;
            game = game.rootCanvas;
            Canvas.renderMode = RenderMode.ScreenSpaceCamera;
            Canvas.worldCamera = game.worldCamera;
            Canvas.planeDistance = game.planeDistance;
            Canvas.sortingLayerID = game.sortingLayerID;
            Canvas.sortingOrder = game.sortingOrder + 50;
            font = sample.font;
            outlined = sample.fontSharedMaterial;
            plain = font.material;
            return true;
        }

        /// <summary>One of the game's own pictures.</summary>
        private Sprite Art(string name)
        {
            Sprite sprite;
            if (art.TryGetValue(name, out sprite) && sprite != null) return sprite;
            if (Time.unscaledTime >= nextSearch)
            {
                foreach (Sprite s in Resources.FindObjectsOfTypeAll<Sprite>()) if (s.texture != null) art[s.name] = s;
                nextSearch = Time.unscaledTime + 5f;
            }
            return art.TryGetValue(name, out sprite) && sprite != null ? sprite : null;
        }

        private Sprite ShipIcon { get { return Art("ShipWhite"); } }
        private Sprite Point { get { return Art("StartShadow"); } }     // points right
        private Sprite Box { get { return Art("Frame"); } }             // eight-sided, any size
        private Sprite Edge { get { return Art("FrameOutline"); } }
        private Sprite Heart { get { return Art("IconCrystalShardOutline"); } }

        /// <summary>Everything stays this far from the edges.</summary>
        private Rect View { get { return new Rect(Vector2.zero, screen); } }

        private Vector2 ToScreen(Vector3 world) { return Vector2.Scale(CameraManager.Camera.WorldToViewportPoint(world), screen); }

        // ---------------------------------------------------------------- the others

        private void DrawPeer(Peer peer)
        {
            Vector2 at = ToScreen(peer.Ship.Visible ? peer.Ship.Position : (Vector3)peer.Pos);
            Talk.Speech speech;
            Talk.Speeches.TryGetValue(peer.Id, out speech);
            Color color = peer.Down ? Alert : peer.Color;
            if (View.Contains(at))
            {
                if (peer.Hat > 0) at.y += 34f;
                Write(peer.Name, at + Vector2.up * 56f, 26f, color);
                if (speech != null) Bubble(at + Vector2.up * 112f, speech, peer.Color);
                return;
            }
            Vector2 mark = Pointer(at, color, ShipIcon, peer.Down ? "caído" : Mathf.RoundToInt(Vector2.Distance(Player.Position, peer.Pos)) + " m");
            if (speech != null) Bubble(mark + (screen / 2f - mark).normalized * 130f, speech, peer.Color, false);
        }

        /// <summary>A badge at the edge of the picture that points outside; returns where it is.</summary>
        private Vector2 Pointer(Vector2 target, Color color, Sprite icon, string caption)
        {
            Vector2 center = screen / 2f, toward = (target - center).normalized;
            float reach = Mathf.Min((center.x - 78f) / Mathf.Max(0.001f, Mathf.Abs(toward.x)), (center.y - (toward.y > 0f ? 180f : 78f)) / Mathf.Max(0.001f, Mathf.Abs(toward.y))); // below our own hearts and the messages
            // It nods towards the target, like the markers of the game's map
            Vector2 at = center + toward * (reach + 5f * Mathf.Sin(Time.unscaledTime * 4f));
            float angle = Mathf.Atan2(toward.y, toward.x) * Mathf.Rad2Deg;
            // One shape with one line around: first the dark of both, then the colours
            Picture(Point, at + toward * 36f, new Vector2(52f, 48f), Ink, angle);
            Picture(Box, at, new Vector2(70f, 70f), Ink);
            Picture(Point, at + toward * 34f, new Vector2(40f, 36f), color, angle);
            Picture(Box, at, new Vector2(60f, 60f), color);
            Picture(Box, at, new Vector2(48f, 48f), Paper);
            if (icon == null) Write("!", at, 40f, color, TextAlignmentOptions.Center, false);
            else Picture(icon, at, new Vector2(34f, 32f), color);
            Write(caption, at + (toward.y < -0.5f ? Vector2.up : Vector2.down) * 50f, 26f, Cream);
            return at;
        }

        private void DrawMark(Talk.Mark mark)
        {
            if (LocationManager.Current == null || mark.Location != LocationManager.Current.Id) return;
            float age = Time.unscaledTime - mark.Born;
            alpha = Mathf.Clamp01(Talk.MarkSeconds - age);
            Vector2 at = ToScreen(mark.Pos);
            if (View.Contains(at))
            {
                float wave = age % 1.2f / 1.2f, size = 36f + 100f * wave;
                Color ring = mark.Color;
                ring.a = 1f - wave;
                Picture(Edge, at, new Vector2(size, size), ring);
                PinAt(at, mark.Color, 10f * Mathf.Abs(Mathf.Sin(age * 3.5f)), mark.Name);
            }
            else Pointer(at, mark.Color, null, mark.Name);
            alpha = 1f;
        }

        /// <summary>A pin like the ones on the game's map, its tip at a point.</summary>
        private void PinAt(Vector2 tip, Color color, float up, string caption)
        {
            Vector2 at = tip + Vector2.up * (52f + up);
            Picture(Point, at + Vector2.down * 26f, new Vector2(50f, 42f), Ink, -90f);
            Picture(Box, at, new Vector2(56f, 56f), Ink);
            Picture(Point, at + Vector2.down * 24f, new Vector2(38f, 31f), color, -90f);
            Picture(Box, at, new Vector2(46f, 46f), color);
            Write("!", at, 38f, Ink, TextAlignmentOptions.Center, false);
            if (caption != "") Write(caption, at + Vector2.up * 44f, 26f, color);
        }

        /// <summary>The game's own balloon, with its tail towards the ship.</summary>
        private void Bubble(Vector2 at, Talk.Speech speech, Color color, bool tail = true)
        {
            alpha = Mathf.Clamp01((speech.Until - Time.unscaledTime) * 3f);
            float w = Write(speech.Text, Vector2.zero, 32f, Ink, TextAlignmentOptions.Center, false) + 60f;
            Vector2 aim = at;
            at.x = Mathf.Clamp(at.x, w / 2f + 8f, screen.x - w / 2f - 8f);
            at.y = Mathf.Clamp(at.y, 44f, screen.y - 44f);
            texts[usedTexts - 1].rectTransform.anchoredPosition = at;
            Picture(Art("DialogBox7"), at, new Vector2(w, 66f), Color.Lerp(color, Color.white, 0.55f));
            if (tail && Mathf.Abs(aim.x - at.x) < w / 2f - 34f) Picture(Art("DialogBox7Pointer"), new Vector2(aim.x, at.y - 40f), new Vector2(34f, 26f), Color.Lerp(color, Color.white, 0.55f));
            alpha = 1f;
        }

        private void Panel(Vector2 at, Vector2 size, Color edge)
        {
            Inked(Box, at, size, edge);
            Picture(Box, at, size - new Vector2(8f, 8f), Paper);
        }

        // ---------------------------------------------------------------- the map

        /// <summary>The others and their marks on the game's map. Who is inside a cave stays where they went in.</summary>
        private void DrawMap()
        {
            foreach (Talk.Mark mark in Talk.Marks.Values)
                if (mark.Location == SRScenes.Overworld.name) PinAt(OnMap(mark.Pos), mark.Color, 6f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 3.5f)), "");
            foreach (Peer p in Coop.Peers)
            {
                if (!p.Alive || p.Outside == null) continue;
                bool inside = p.Location != SRScenes.Overworld.name;
                Vector2 at = OnMap(p.Outside.Value);
                alpha = inside ? 0.75f : 1f;
                Inked(ShipIcon, at, new Vector2(30f, 28f), p.Down ? Alert : p.Color, 0f, 4f);
                Write(p.Name + (inside ? " (adentro)" : ""), at + Vector2.down * 32f, 24f, p.Color);
            }
            alpha = 1f;
        }

        private static readonly System.Reflection.FieldInfo mapContent = HarmonyLib.AccessTools.Field(typeof(Map), "content");

        private Vector2 OnMap(Vector2 world)
        {
            // The game places things on the map as it is before moving or zooming it.
            var content = (RectTransform)mapContent.GetValue(UIManager.Map);
            Vector3 local = content.parent.InverseTransformPoint(Map.GetPosAtScale(world));
            return Vector2.Scale(Canvas.worldCamera.WorldToViewportPoint(content.TransformPoint(local)), screen);
        }

        // ---------------------------------------------------------------- how the others are

        private readonly Dictionary<byte, int> lastHp = new Dictionary<byte, int>();
        private readonly Dictionary<byte, float> brightUntil = new Dictionary<byte, float>();

        /// <summary>Bottom left, small and faint; it lights up for a moment when somebody's life changes or is low.</summary>
        private void DrawCrew()
        {
            float y = 150f; // above the coins and the map key
            foreach (Peer p in Coop.Peers.OrderByDescending(p => p.Id))
            {
                if (!p.Alive || p.HpMax == 0) continue;
                int before;
                float until;
                if (!lastHp.TryGetValue(p.Id, out before) || before != p.Hp) brightUntil[p.Id] = Time.unscaledTime + 3f;
                lastHp[p.Id] = p.Hp;
                brightUntil.TryGetValue(p.Id, out until);
                bool low = p.Down || p.Hp <= 2;
                alpha = low ? 1f : Mathf.Lerp(0.45f, 1f, until - Time.unscaledTime);
                float x = 44f;
                Inked(ShipIcon, new Vector2(x, y), new Vector2(28f, 26f), p.Down ? Alert : p.Color, 0f, 4f);
                x += 34f;
                if (p.Down) x += Write("caído", new Vector2(x - 14f, y), 24f, Alert, TextAlignmentOptions.Left) + 14f;
                else
                    for (int i = 0; i < p.HpMax; i++, x += 21f)
                        Inked(Heart, new Vector2(x, y), new Vector2(15f, 13f), i < p.Hp ? p.Color : Paper, 0f, 3f);
                if (!p.Here) Write(p.Name + ", en otro mapa", new Vector2(x, y), 24f, p.Color, TextAlignmentOptions.Left);
                y += 36f;
            }
            alpha = 1f;
        }

        // ---------------------------------------------------------------- messages

        private void DrawHint()
        {
            string hint = Ghost.Hint(Menu.GiveUpKey);
            if (hint == null) return;
            var at = new Vector2(screen.x / 2f, 96f);
            float w = Write(hint, at, 26f, Cream);
            Panel(at, new Vector2(w + 48f, 48f), Coop.MyColor);
        }

        private void DrawNews()
        {
            float y = screen.y - 92f;
            Coop coop = Coop.Instance;
            if (!Menu.Instance.IsOpen && coop.Status != "" && Time.unscaledTime < coop.StatusUntil)
            {
                var at = new Vector2(screen.x / 2f, y);
                Panel(at, new Vector2(Write(coop.Status, at, 28f, Cream) + 52f, 50f), Gold);
                y -= 62f;
            }
            foreach (Menu.News n in Menu.Recent())
            {
                float age = Time.unscaledTime - n.Born, left = Menu.NewsSeconds - age;
                alpha = Mathf.Clamp01(Mathf.Min(age, left) * 4f);
                var at = new Vector2(screen.x / 2f, y + 24f * (1f - Mathf.Clamp01(age * 4f)));
                float w = Write(n.Text, at, 28f, Cream);
                Panel(at, new Vector2(w + 52f, 50f), n.Color);
                y -= 62f;
            }
            alpha = 1f;
        }

        private void DrawOptions()
        {
            string[] options = Talk.Options;
            if (options == null) return;
            const float cell = 220f, row = 50f;
            const int columns = 5;
            int rows = (options.Length + columns - 1) / columns;
            var size = new Vector2(columns * cell + 30f, rows * row + 62f);
            var middle = new Vector2(screen.x / 2f, 170f + size.y / 2f);
            Panel(middle, size, Coop.MyColor);
            Write(Talk.ShowingFaces ? "Emotes" : "Frases", middle + Vector2.up * (size.y / 2f - 28f), 26f, Coop.MyColor);
            for (int i = 0; i < options.Length; i++)
            {
                var at = new Vector2(middle.x + (i % columns - (columns - 1) / 2f) * cell, middle.y + size.y / 2f - 76f - i / columns * row);
                bool chosen = DeviceManager.IsGamepad && i == Talk.Selected;
                if (chosen) Picture(Edge, at, new Vector2(cell - 10f, row - 6f), Coop.MyColor);
                Write((DeviceManager.IsGamepad ? "" : (i + 1) % 10 + "  ") + options[i], at, 24f, Cream);
            }
        }

        private static readonly string[] columnsOfScore = { "Daño", "Bajas", "Caídas", "Revividas", "Monedas", "Objetos" };

        private void DrawScore()
        {
            List<Score> all = Score.All();
            const float column = 150f, row = 46f, names = 300f;
            var size = new Vector2(names + columnsOfScore.Length * column + 50f, all.Count * row + 140f);
            var middle = new Vector2(screen.x / 2f, screen.y / 2f);
            Panel(middle, size, Coop.MyColor);
            float top = middle.y + size.y / 2f, left = middle.x - size.x / 2f + 30f;
            Write("Resumen de la sesión  ·  " + Score.Length, new Vector2(middle.x, top - 34f), 32f, Cream);
            for (int c = 0; c < columnsOfScore.Length; c++) Write(columnsOfScore[c], new Vector2(left + names + column * (c + 0.5f), top - 86f), 22f, SGColors.GoldPale);
            for (int i = 0; i < all.Count; i++)
            {
                Score s = all[i];
                float y = top - 86f - row * (i + 1);
                Write(s.Name, new Vector2(left, y), 26f, s.Color, TextAlignmentOptions.Left);
                string[] cells = { Mathf.RoundToInt(s.Damage).ToString(), "" + s.Kills, "" + s.Falls, "" + s.Revived, "" + s.Coins, "" + s.Items };
                for (int c = 0; c < cells.Length; c++) Write(cells[c], new Vector2(left + names + column * (c + 0.5f), y), 26f, Cream);
            }
        }
    }
}

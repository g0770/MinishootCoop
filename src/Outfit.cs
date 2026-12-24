using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>
    /// The trail and the hat of a ship. They follow it from outside: anything hung from the player would change the list of effects
    /// that every machine counts, and would be copied into the others' ships.
    /// </summary>
    public class Outfit
    {
        private GameObject go;
        private TrailRenderer trail;
        private SpriteRenderer hat;
        private int trailShown = -1, hatShown = -1;

        /// <summary>Colour and hat count from 1; 0 is none.</summary>
        public void Follow(SpriteRenderer ship, bool visible, float alpha, int color, int hatNumber)
        {
            if (ship == null || !visible || color == 0 && hatNumber == 0) { Drop(); return; }
            if (go == null) Make(ship);
            Vector3 at = ship.transform.position;
            bool jumped = (go.transform.position - at).sqrMagnitude > 16f;
            go.transform.position = at;
            float size = Mathf.Abs(ship.transform.lossyScale.x);
            trail.transform.position = at - ship.transform.up * 0.5f * size;
            if (jumped) trail.Clear();
            if (color != trailShown)
            {
                trailShown = color;
                trail.emitting = color > 0;
                trail.Clear();
                if (color > 0)
                {
                    Color c = Peer.Colors[(color - 1) % Peer.Colors.Length];
                    trail.startColor = c;
                    c.a = 0f;
                    trail.endColor = c;
                }
            }
            if (hatNumber != hatShown)
            {
                hatShown = hatNumber;
                hat.sprite = hatNumber > 0 ? Hats.Get(hatNumber - 1) : null;
            }
            // On the back, away from the nose, and it turns with the ship
            hat.transform.position = at - ship.transform.up * 0.32f * size;
            hat.transform.rotation = ship.transform.rotation * Quaternion.Euler(0f, 0f, 180f);
            hat.transform.localScale = Vector3.one * 0.8f * size;
            hat.color = new Color(1f, 1f, 1f, alpha);
        }

        private void Make(SpriteRenderer ship)
        {
            go = new GameObject("CoopOutfit");
            Object.DontDestroyOnLoad(go);
            go.transform.position = ship.transform.position;
            trail = new GameObject("Trail").AddComponent<TrailRenderer>();
            trail.transform.SetParent(go.transform, false);
            trail.transform.position = ship.transform.position;
            trail.material = new Material(Shader.Find("Sprites/Default"));
            trail.time = 0.45f;
            trail.minVertexDistance = 0.1f;
            trail.startWidth = 0.55f;
            trail.endWidth = 0.05f;
            trail.sortingLayerID = ship.sortingLayerID;
            trail.sortingOrder = ship.sortingOrder - 1;
            hat = new GameObject("Hat").AddComponent<SpriteRenderer>();
            hat.transform.SetParent(go.transform, false);
            hat.sortingLayerName = SRSortingLayers.ShipsTop.name; // over the walls above the ship
            trailShown = hatShown = -1;
        }

        public void Drop()
        {
            if (go == null) return;
            Object.Destroy(trail.material);
            Object.Destroy(go);
            go = null;
        }
    }

    /// <summary>The hats, drawn here like the game draws: flat pieces with straight edges and a dark line around.</summary>
    public static class Hats
    {
        public static readonly string[] Names = { "Galera", "Corona", "Gorro navideño", "Gorro de fiesta", "Mago", "Vaquero" };

        private class Piece { public Color Color; public Vector2[] Points; }

        private static Piece P(int rgb, params float[] xy)
        {
            return new Piece
            {
                Color = new Color((rgb >> 16) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f),
                Points = Enumerable.Range(0, xy.Length / 2).Select(i => new Vector2(xy[i * 2], xy[i * 2 + 1])).ToArray()
            };
        }

        // On a square of 100 by 100, from the bottom left. Later pieces go on top.
        private static readonly Piece[][] shapes =
        {
            new[]
            {
                P(0x3B2A5C, 24,24, 20,84, 80,84, 76,24), P(0x5B4390, 29,40, 26,80, 42,80, 43,40),
                P(0xE8453C, 24,24, 23,40, 77,40, 76,24), P(0x3B2A5C, 6,14, 12,28, 88,28, 94,14), P(0x5B4390, 13,20, 16,26, 60,26, 60,20)
            },
            new[]
            {
                P(0xFFC93C, 14,14, 8,72, 31,48, 50,84, 69,48, 92,72, 86,14), P(0xFFE98A, 19,34, 16,58, 32,42, 48,72, 48,34),
                P(0xF08A24, 14,14, 13,30, 87,30, 86,14), P(0x39F4E2, 50,14, 41,22, 50,31, 59,22), P(0xE8453C, 26,17, 21,22, 26,27, 31,22), P(0xE8453C, 74,17, 69,22, 74,27, 79,22)
            },
            new[]
            {
                P(0xE8453C, 16,24, 30,66, 56,88, 84,68, 90,44, 84,24), P(0xB02A30, 58,24, 62,56, 74,66, 82,46, 84,24),
                P(0xFFF7E0, 8,10, 6,22, 12,32, 88,32, 94,22, 92,10), P(0xE2D3B0, 50,10, 52,18, 93,18, 92,10),
                P(0xFFF7E0, 80,30, 74,38, 76,48, 84,54, 93,50, 97,40, 91,31)
            },
            new[]
            {
                P(0xFF6FC0, 22,10, 50,86, 78,10), P(0x39F4E2, 28,26, 34,42, 70,30, 75,18), P(0xFFD84A, 39,56, 44,70, 58,64, 63,51),
                P(0xFFD84A, 50,72, 41,78, 41,88, 50,95, 59,88, 59,78)
            },
            new[]
            {
                P(0x7A45D6, 22,24, 36,62, 30,92, 58,72, 78,24), P(0xA274F2, 28,30, 41,62, 37,82, 48,70, 46,30),
                P(0xFFC93C, 22,22, 26,36, 74,36, 78,22), P(0x7A45D6, 3,12, 16,26, 84,26, 97,12), P(0xFFE98A, 58,44, 53,50, 58,57, 63,50)
            },
            new[]
            {
                P(0xB8692C, 26,28, 30,74, 42,68, 50,72, 58,68, 70,74, 74,28), P(0xDB8E45, 31,40, 34,68, 43,62, 45,40),
                P(0x5A2413, 26,28, 27,42, 73,42, 74,28), P(0xB8692C, 2,38, 12,18, 88,18, 98,38, 82,30, 18,30), P(0xDB8E45, 13,24, 20,27, 58,27, 58,22, 15,22)
            }
        };

        private static readonly Sprite[] made = new Sprite[shapes.Length];

        public static Sprite Get(int index)
        {
            index %= shapes.Length;
            if (made[index] == null) made[index] = Draw(shapes[index]);
            return made[index];
        }

        private static Sprite Draw(Piece[] pieces)
        {
            const int size = 128, margin = 6;
            const float line = 5f;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var at = new Vector2(x + 0.5f - margin, y + 0.5f - margin) * (100f / (size - 2 * margin));
                    float outside = float.MaxValue;
                    Color color = Hud.Ink;
                    foreach (Piece piece in pieces)
                    {
                        float d = Distance(piece.Points, at);
                        outside = Mathf.Min(outside, d);
                        // A thin line between the pieces too, softened over a pixel
                        color = Color.Lerp(color, piece.Color, Mathf.Clamp01(0.5f - d));
                    }
                    color.a = Mathf.Clamp01(line + 0.5f - outside);
                    pixels[y * size + x] = color;
                }
            texture.SetPixels(pixels);
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.25f), 90f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        /// <summary>From a point to the edge of a shape; negative inside.</summary>
        public static float Distance(Vector2[] shape, Vector2 at)
        {
            float best = float.MaxValue;
            bool inside = false;
            for (int i = 0, j = shape.Length - 1; i < shape.Length; j = i++)
            {
                Vector2 a = shape[j], b = shape[i], along = b - a;
                best = Mathf.Min(best, (at - a - along * Mathf.Clamp01(Vector2.Dot(at - a, along) / along.sqrMagnitude)).sqrMagnitude);
                if (a.y > at.y != b.y > at.y && at.x < a.x + along.x * (at.y - a.y) / along.y) inside = !inside;
            }
            return inside ? -Mathf.Sqrt(best) : Mathf.Sqrt(best);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DG.Tweening;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MinishootCoop
{
    /// <summary>
    /// Another player's ship: a copy of the player with only what is drawn (sprites, animator, particles and trails), moved
    /// and animated with what the partner's machine reports.
    /// </summary>
    public class Avatar
    {
        private readonly Peer peer;
        private readonly Outfit outfit = new Outfit();
        private static readonly Outfit ownOutfit = new Outfit();

        // What the partner reports
        private readonly Track body = new Track();   // position and angle
        private readonly Track pose = new Track();   // inner part: jumps and emotes
        private readonly Track scales = new Track(); // whole ship (x) and its roll (y)
        private int animation;
        private ulong effectsOn;
        private int effectCount;

        // The copy
        private GameObject go;
        private Transform ship, tweenable, effects;
        private Animator animator;
        private SpriteRenderer[] sprites;
        private Component[] emitters;
        private int animationShown;
        private ulong effectsShown;

        // The local ship's own effects, to report them
        private static Player effectsOwner;
        private static Component[] ownEffects;

        public Avatar(Peer peer) { this.peer = peer; }

        public bool Visible { get { return go != null && go.activeSelf; } }
        public Vector3 Position { get { return go.transform.position; } }

        public Transform Body { get { return go.transform; } }

        /// <summary>The bounce of an emote.</summary>
        public void Squish()
        {
            tweenable.DOKill();
            tweenable.localScale = Vector3.one;
            tweenable.DOPunchScale(Vector3.one * 0.18f, 0.5f, 2, 0f);
        }

        private static Component[] EffectsOf(Transform root)
        {
            return root.GetComponentsInChildren<Component>(true).Where(c => c is ParticleSystem || c is TrailRenderer).Take(64).ToArray();
        }

        // ---------------------------------------------------------------- messages

        public static void Write(BinaryWriter w)
        {
            Player p = Player.Instance;
            if (effectsOwner != p)
            {
                effectsOwner = p;
                ownEffects = EffectsOf(p.transform);
            }
            w.Write(p.transform.position.x);
            w.Write(p.transform.position.y);
            w.Write(p.transform.eulerAngles.z);
            w.Write(p.Tweenable.localPosition.x);
            w.Write(p.Tweenable.localPosition.y);
            w.Write(p.Tweenable.localEulerAngles.z);
            w.Write(p.transform.localScale.x);
            w.Write(p.Effects.localScale.y);
            w.Write(p.Animator.isActiveAndEnabled ? p.Animator.GetCurrentAnimatorStateInfo(0).shortNameHash : 0);
            ulong on = 0;
            for (int i = 0; i < ownEffects.Length; i++)
            {
                var particles = ownEffects[i] as ParticleSystem;
                var trail = ownEffects[i] as TrailRenderer;
                if (particles != null ? particles.isEmitting : trail != null && trail.emitting && trail.gameObject.activeInHierarchy) on |= 1UL << i;
            }
            w.Write((byte)ownEffects.Length);
            w.Write(on);
        }

        public Vector2 Read(BinaryReader r, float time)
        {
            var pos = new Vector2(r.ReadSingle(), r.ReadSingle());
            body.Add(time, pos, r.ReadSingle());
            pose.Add(time, new Vector2(r.ReadSingle(), r.ReadSingle()), r.ReadSingle());
            scales.Add(time, new Vector2(r.ReadSingle(), r.ReadSingle()), 0f);
            animation = r.ReadInt32();
            effectCount = r.ReadByte();
            effectsOn = r.ReadUInt64();
            return pos;
        }

        public void Forget()
        {
            Drop();
            body.Clear();
            pose.Clear();
            scales.Clear();
        }

        // ---------------------------------------------------------------- copy

        public void Drop()
        {
            outfit.Drop();
            if (tweenable != null) tweenable.DOKill();
            if (go != null) Object.Destroy(go);
            go = null;
        }

        public void Update()
        {
            if (go == null && Player.Instance != null && Player.Instance.Active && !Ghost.Down) Build();
            if (go == null) return;
            bool wasVisible = go.activeSelf;
            go.SetActive(peer.Here && !body.Empty);
            if (!go.activeSelf) { outfit.Drop(); return; }
            if (!wasVisible)
            {
                animationShown = 0;
                effectsShown = 0;
            }

            Vector2 pos, inner, scale;
            float angle, spin, none;
            body.Now(peer.Clock, out pos, out angle);
            pose.Now(peer.Clock, out inner, out spin);
            scales.Now(peer.Clock, out scale, out none);
            bool jumped = !wasVisible || ((Vector2)go.transform.position - pos).sqrMagnitude > 16f;
            go.transform.position = new Vector3(pos.x, pos.y, Player.Position.z);
            ship.localEulerAngles = new Vector3(0f, 0f, angle);
            ship.localScale = new Vector3(scale.x, scale.x, 1f);
            tweenable.localPosition = inner;
            tweenable.localEulerAngles = new Vector3(0f, 0f, spin);
            effects.localScale = new Vector3(effects.localScale.x, scale.y, 1f);

            if (animation != animationShown && animation != 0)
            {
                animationShown = animation;
                animator.Play(animation, 0, 0f);
            }
            ulong on = effectCount == emitters.Length ? effectsOn : 0;
            for (int i = 0; i < emitters.Length; i++)
            {
                if (emitters[i] == null) continue;
                bool want = (on >> i & 1) != 0, had = (effectsShown >> i & 1) != 0;
                var particles = emitters[i] as ParticleSystem;
                if (particles == null)
                {
                    var trail = (TrailRenderer)emitters[i];
                    trail.emitting = want;
                    if (jumped) trail.Clear();
                }
                else if (want && !had) particles.Play(false);
                else if (!want && had) particles.Stop(false);
            }
            effectsShown = on;

            foreach (SpriteRenderer sprite in sprites)
            {
                Color c = sprite.color;
                c.a = peer.Down ? Ghost.Alpha : 1f;
                sprite.color = c;
            }
            outfit.Follow(sprites.FirstOrDefault(), true, peer.Down ? Ghost.Alpha : 1f, peer.Trail, peer.Hat);
        }

        private static bool IsShip(Player player, SpriteRenderer sprite)
        {
            return sprite != null && sprite.sharedMaterial != null && sprite.sharedMaterial.name.StartsWith("ShipPlayer") && player.Sprites.Contains(sprite);
        }

        private static SpriteRenderer ownBody;

        /// <summary>Our own trail and hat, only while playing with others.</summary>
        public static void DressOwn(bool playing)
        {
            Player player = Player.Instance;
            if (!playing || player == null) { ownOutfit.Drop(); return; }
            if (ownBody == null) ownBody = player.GetComponentsInChildren<SpriteRenderer>(true).FirstOrDefault(s => IsShip(player, s));
            ownOutfit.Follow(ownBody, player.gameObject.activeInHierarchy && !player.Destroyable.IsDestroyed, Ghost.Down ? Ghost.Alpha : 1f, Menu.Trail, Menu.Hat);
        }

        private static Player paintedShip;
        private static int paintedLook = -1;
        private static Color paintedTint;
        private static SpriteRenderer[] ownSprites = new SpriteRenderer[0];
        private static Color[] shown;

        /// <summary>
        /// Our own ship in the colour we chose; -1 leaves the game's, which is white. The game whitens it again with every
        /// hit and every respawn, so this looks at it every frame.
        /// </summary>
        public static void PaintOwn(int look)
        {
            Player player = Player.Instance;
            if (player == null || look < 0 && paintedLook < 0) return;
            if (paintedShip != player || ownSprites.Length == 0 || ownSprites[0] == null)
            {
                paintedShip = player;
                ownSprites = player.GetComponentsInChildren<SpriteRenderer>(true).Where(s => IsShip(player, s)).ToArray();
                shown = new Color[ownSprites.Length];
            }
            Color tint = look < 0 ? Color.white : Peer.Colors[look];
            if (Ghost.Down) tint.a = Ghost.Alpha;
            for (int i = 0; i < ownSprites.Length; i++)
            {
                SpriteRenderer s = ownSprites[i];
                if (s == null || s.color == shown[i] && tint == paintedTint) continue;
                bool blinking = DOTween.IsTweening(s);
                // The blink of a hit goes from the white it finds here to grey and back: paint over it, but not its start.
                if (blinking && (s.color == Color.white || s.color == shown[i])) continue;
                s.color = shown[i] = blinking ? s.color * tint : tint;
            }
            paintedTint = tint;
            paintedLook = look;
        }

        private void Build()
        {
            Player source = Player.Instance;
            go = new GameObject("CoopPartner");
            Object.DontDestroyOnLoad(go);
            // Nothing in the copy may wake up: its scripts would replace the player's singletons.
            go.SetActive(false);
            GameObject copy = Object.Instantiate(source.gameObject, go.transform);
            ship = copy.transform;
            ship.localPosition = Vector3.zero;

            var drawn = new HashSet<int>();
            SpriteRenderer[] all = source.GetComponentsInChildren<SpriteRenderer>(true);
            // Only the ship itself: its crystal's light rays and the bar flashes use other materials.
            for (int i = 0; i < all.Length; i++)
                if (IsShip(source, all[i])) drawn.Add(i);

            // Dependents come after what they need, so going backwards satisfies [RequireComponent]
            foreach (bool scripts in new[] { true, false })
                foreach (Component c in copy.GetComponentsInChildren<Component>(true).Reverse().ToArray())
                {
                    if (c == null || c is MonoBehaviour != scripts || c is Transform || c is SpriteRenderer || c is Animator
                        || c is ParticleSystem || c is ParticleSystemRenderer || c is TrailRenderer) continue;
                    Object.DestroyImmediate(c);
                }
            foreach (Transform t in copy.GetComponentsInChildren<Transform>(true)) t.tag = "Untagged";

            SpriteRenderer[] copies = copy.GetComponentsInChildren<SpriteRenderer>(true);
            sprites = copies.Where((s, i) => drawn.Contains(i)).ToArray();
            foreach (SpriteRenderer s in copies.Except(sprites)) s.enabled = false;
            foreach (SpriteRenderer s in sprites)
            {
                s.color = peer.Color; // not on top of our own colour or of a blink
                s.material = new Material(s.sharedMaterial);
                if (s.material.HasProperty("_FlashIntensity")) s.material.SetFloat("_FlashIntensity", 0f);
                if (s.material.HasProperty("_Fade")) s.material.SetFloat("_Fade", 1f);
            }

            tweenable = Twin(source.Tweenable, source.transform);
            effects = Twin(source.Effects, source.transform);
            animator = Twin(source.Animator.transform, source.transform).GetComponent<Animator>();
            emitters = EffectsOf(ship);
            for (int i = 0; i < emitters.Length; i++)
            {
                if (emitters[i].GetComponentsInParent<Transform>(true).Any(t => t.name.StartsWith("CrystalShine"))) { emitters[i] = null; continue; }
                var particles = emitters[i] as ParticleSystem;
                if (particles == null) continue;
                ParticleSystem.MainModule main = particles.main;
                main.playOnAwake = false;
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            animationShown = 0;
            effectsShown = 0;
        }

        /// <summary>The same object inside the copy.</summary>
        private Transform Twin(Transform original, Transform root)
        {
            return original == root ? ship : Twin(original.parent, root).GetChild(original.GetSiblingIndex());
        }
    }
}

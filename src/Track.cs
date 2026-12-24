using System.Collections.Generic;
using UnityEngine;

namespace MinishootCoop
{
    /// <summary>Difference between this machine's clock and another player's, plus the fastest trip seen lately.</summary>
    public class Clock
    {
        private float offset;
        private bool known;

        public void Hear(float sentAt)
        {
            float now = Time.unscaledTime - sentAt;
            offset = !known || now < offset ? now : Mathf.Lerp(offset, now, 0.02f);
            known = true;
        }

        public float Now { get { return Time.unscaledTime - offset; } }
    }

    /// <summary>
    /// Recent positions of something the partner moves. It is drawn slightly in the past, between two known positions, so
    /// it glides instead of jumping with every message.
    /// </summary>
    public class Track
    {
        private const float Delay = 0.1f;
        private const float JumpDistance = 4f; // between two messages: a teleport, not a movement

        private struct Sample { public float Time; public Vector2 Pos; public float Angle; }

        private readonly List<Sample> samples = new List<Sample>();

        public bool Empty { get { return samples.Count == 0; } }

        public void Clear() { samples.Clear(); }

        /// <summary>False if it arrived out of order.</summary>
        public bool Add(float time, Vector2 pos, float angle)
        {
            if (samples.Count > 0 && time <= samples[samples.Count - 1].Time) return false;
            samples.Add(new Sample { Time = time, Pos = pos, Angle = angle });
            if (samples.Count > 10) samples.RemoveAt(0);
            return true;
        }

        public void Now(Clock clock, out Vector2 pos, out float angle) { At(clock.Now - Delay, out pos, out angle); }

        public void At(float time, out Vector2 pos, out float angle)
        {
            int next = samples.FindIndex(s => s.Time > time);
            Sample to = samples[next < 0 ? samples.Count - 1 : next];
            pos = to.Pos;
            angle = to.Angle;
            if (next <= 0) return;
            Sample from = samples[next - 1];
            if ((to.Pos - from.Pos).sqrMagnitude > JumpDistance * JumpDistance) { pos = from.Pos; angle = from.Angle; return; }
            float k = (time - from.Time) / (to.Time - from.Time);
            pos = Vector2.Lerp(from.Pos, to.Pos, k);
            angle = Mathf.LerpAngle(from.Angle, to.Angle, k);
        }
    }
}

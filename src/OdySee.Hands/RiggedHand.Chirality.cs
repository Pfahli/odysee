using System.Numerics;

namespace OdySee.Hands
{
    /// <summary>Which hand the landmarks geometrically are (labels from trackers are often mirrored).</summary>
    public static class HandChirality
    {
        /// <summary>
        /// Positive = right hand, negative = left hand. Fingers and thumb flex towards the palm; with n = (wrist→middle knuckle)
        /// × (index→pinky knuckle) in a right-handed frame, the palm side is +n for a right hand and −n for a left hand.
        /// Near 0 for a flat hand (then the label decides).
        /// </summary>
        public static float Score(HandLandmarks h)
        {
            Vector3 P(int i) => new Vector3(h.Points[i].X, -h.Points[i].Y, -h.Points[i].Z);
            var x = P(9) - P(0); if (x.LengthSquared() < 1e-12f) return 0; x = Vector3.Normalize(x);
            var lat = P(17) - P(5); lat -= Vector3.Dot(lat, x) * x; if (lat.LengthSquared() < 1e-12f) return 0;
            var n = Vector3.Cross(x, Vector3.Normalize(lat));
            float s = 0;
            foreach (int f in new[] { 5, 9, 13, 17 }) { var d = P(f + 3) - P(f); if (d.LengthSquared() > 1e-12f) s += Vector3.Dot(Vector3.Normalize(d), n); }
            var t = P(4) - P(2); if (t.LengthSquared() > 1e-12f) s += Vector3.Dot(Vector3.Normalize(t), n);
            return s / 5;
        }

        /// <summary>The hand side to render: geometry when it is clear, otherwise the label (mirrored when <paramref name="labelMirrored"/>).</summary>
        public static Handedness Resolve(HandLandmarks h, bool labelMirrored = false, float threshold = 0.12f)
        {
            float s = Score(h);
            if (s > threshold) return Handedness.Right;
            if (s < -threshold) return Handedness.Left;
            bool left = h.Handedness == Handedness.Left;
            return left ^ labelMirrored ? Handedness.Left : Handedness.Right;
        }
    }
}

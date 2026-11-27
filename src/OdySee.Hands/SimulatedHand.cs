using OdySee.Camera;

namespace OdySee.Hands
{
    /// <summary>
    /// Builds plausible 21-point hands for tests and for the hub's "simulator" source (no camera or model needed).
    /// (u, v) = middle-finger knuckle in normalised image coordinates; size = wrist→knuckle distance; pinch 0 = open, 1 = tips touching.
    /// </summary>
    public static class SimulatedHand
    {
        /// <summary>CreatePose uses the anatomical model (default) instead of the simple stick geometry.</summary>
        public static bool UseKinematicModel = true;

        public static HandLandmarks Create(float u, float v, float size = 0.12f, float pinch = 0f, Handedness hand = Handedness.Right, double time = 0)
        {
            var h = new HandLandmarks { Handedness = hand, Confidence = 0.95f, Time = time };
            float s = size / 0.12f;
            Vec3 P(float dx, float dy) => new Vec3(u + dx * s, v + dy * s, 0);
            h[Joint.Wrist] = P(0, 0.12f);
            h[Joint.ThumbCmc] = P(-0.05f, 0.09f); h[Joint.ThumbMcp] = P(-0.08f, 0.06f); h[Joint.ThumbIp] = P(-0.10f, 0.03f);
            h[Joint.IndexMcp] = P(-0.03f, 0.005f); h[Joint.IndexPip] = P(-0.035f, -0.04f); h[Joint.IndexDip] = P(-0.038f, -0.07f);
            h[Joint.MiddleMcp] = P(0, 0); h[Joint.MiddlePip] = P(0, -0.045f); h[Joint.MiddleDip] = P(0, -0.075f); h[Joint.MiddleTip] = P(0, -0.10f);
            h[Joint.RingMcp] = P(0.025f, 0.005f); h[Joint.RingPip] = P(0.03f, -0.035f); h[Joint.RingDip] = P(0.032f, -0.06f); h[Joint.RingTip] = P(0.034f, -0.08f);
            h[Joint.PinkyMcp] = P(0.05f, 0.015f); h[Joint.PinkyPip] = P(0.056f, -0.015f); h[Joint.PinkyDip] = P(0.06f, -0.035f); h[Joint.PinkyTip] = P(0.062f, -0.05f);
            // open fingertip positions, moved towards their midpoint by `pinch`
            var indexOpen = P(-0.04f, -0.10f);
            var thumbOpen = P(-0.12f, 0.00f);
            var mid = Vec3.Lerp(indexOpen, thumbOpen, 0.5f);
            pinch = Math.Clamp(pinch, 0f, 1f);
            h[Joint.IndexTip] = Vec3.Lerp(indexOpen, mid, pinch);
            h[Joint.ThumbTip] = Vec3.Lerp(thumbOpen, mid, pinch);
            return h;
        }

        /// <summary>A hand in a given pose (fingers folded towards the palm as needed). Pinch = thumb and index tips touching.</summary>
        public static HandLandmarks CreatePose(float u, float v, HandPose pose, float size = 0.12f, Handedness hand = Handedness.Right, double time = 0)
        {
            // anatomically proportioned model (HandKinematics); the simple geometry below stays as a fallback
            if (UseKinematicModel && pose != HandPose.Unknown) return HandKinematics.Create(u, v, pose, size, hand, time);
            var h = Create(u, v, size, pose == HandPose.Pinch ? 1f : 0f, hand, time);
            if (pose == HandPose.Open || pose == HandPose.Pinch || pose == HandPose.Unknown) return h;
            float s = size / 0.12f;
            void Fold(Joint mcp, Joint pip, Joint dip, Joint tip)
            {
                var m = h[mcp];
                h[pip] = m + new Vec3(0, -0.03f * s, 0);   // knuckle bent forward: PIP stays out
                h[dip] = m + new Vec3(0, -0.005f * s, 0);
                h[tip] = m + new Vec3(0, 0.02f * s, 0);    // fingertip tucked towards the palm
            }
            bool keepIndex = pose == HandPose.Point || pose == HandPose.Victory, keepMiddle = pose == HandPose.Victory;
            if (!keepIndex) Fold(Joint.IndexMcp, Joint.IndexPip, Joint.IndexDip, Joint.IndexTip);
            if (!keepMiddle) Fold(Joint.MiddleMcp, Joint.MiddlePip, Joint.MiddleDip, Joint.MiddleTip);
            Fold(Joint.RingMcp, Joint.RingPip, Joint.RingDip, Joint.RingTip);
            Fold(Joint.PinkyMcp, Joint.PinkyPip, Joint.PinkyDip, Joint.PinkyTip);
            Vec3 P(float dx, float dy) => new Vec3(u + dx * s, v + dy * s, 0);
            switch (pose)
            {
                case HandPose.ThumbsUp: h[Joint.ThumbIp] = P(-0.07f, -0.04f); h[Joint.ThumbTip] = P(-0.06f, -0.09f); break;
                case HandPose.ThumbsDown: h[Joint.ThumbIp] = P(-0.07f, 0.17f); h[Joint.ThumbTip] = P(-0.06f, 0.24f); break;
                default: h[Joint.ThumbIp] = P(-0.04f, 0.05f); h[Joint.ThumbTip] = P(-0.01f, 0.04f); break; // thumb across the palm
            }
            return h;
        }
    }

    /// <summary>A landmark source driven by code (e.g. the mouse in the hub's simulator mode). Ignores camera frames.</summary>
    public sealed class SimulatedHandSource : IHandLandmarkSource
    {
        public string Name => "Simulator";
        public bool IsReady => true;
        public string NotReadyReason => null;
        public volatile HandLandmarks Current;
        public IReadOnlyList<HandLandmarks> Detect(CameraFrame frame, double t)
        {
            var c = Current;
            return c == null ? Array.Empty<HandLandmarks>() : new[] { c };
        }
        public void Dispose() { }
    }
}

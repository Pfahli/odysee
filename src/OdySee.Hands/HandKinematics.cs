namespace OdySee.Hands
{
    /// <summary>
    /// Anatomically proportioned hand model (forward kinematics) producing the 21 MediaPipe landmarks for a pose.
    /// Proportions are fractions of hand length (wrist crease → middle fingertip) after published anthropometric data
    /// (metacarpals and phalanges, adult average); joints bend in each finger's plane (palm direction × palm normal).
    /// View: a right hand with the palm facing the viewer/camera (thumb on the left), y up in model space;
    /// output is in image coordinates (y down). Also exposes per-finger widths for drawing a hand silhouette.
    /// </summary>
    public static class HandKinematics
    {
        // knuckle (MCP) positions relative to the wrist, in hand lengths (x: thumb side negative, y: towards the fingers)
        private static readonly (float x, float y)[] Mcp = { (-0.165f, 0.425f), (-0.050f, 0.445f), (0.060f, 0.422f), (0.160f, 0.375f) };
        // phalanx lengths (proximal, middle, distal) for index, middle, ring, little finger
        private static readonly (float p, float m, float d)[] Phalanx = { (0.215f, 0.128f, 0.098f), (0.240f, 0.150f, 0.105f), (0.226f, 0.142f, 0.100f), (0.178f, 0.104f, 0.090f) };
        /// <summary>Finger widths (index, middle, ring, little, thumb) in hand lengths, for drawing.</summary>
        public static readonly float[] Width = { 0.098f, 0.102f, 0.094f, 0.082f, 0.112f };
        private static readonly (float x, float y, float z) ThumbCmc = (-0.150f, 0.110f, 0.03f);
        private static readonly (float m, float p, float d) ThumbLen = (0.235f, 0.168f, 0.128f);

        private struct FingerPose { public float Splay, Mcp, Pip, Dip; public FingerPose(float s, float a, float b, float c) { Splay = s; Mcp = a; Pip = b; Dip = c; } }
        private struct ThumbPose { public float Ax, Ay, Az, Cmc, MpJ, Ip; public ThumbPose(float ax, float ay, float az, float c, float m, float i) { Ax = ax; Ay = ay; Az = az; Cmc = c; MpJ = m; Ip = i; } }

        private static readonly FingerPose Straight = new FingerPose(0, 4, 4, 2);
        private static readonly FingerPose Curled = new FingerPose(0, 88, 102, 62);

        /// <summary>Model-space joints (hand length = 1, y up, z towards the viewer) for a pose.</summary>
        public static Vec3[] Joints(HandPose pose)
        {
            var f = new FingerPose[4];
            ThumbPose th;
            float[] splayOpen = { -9, -1, 6, 14 };
            switch (pose)
            {
                case HandPose.Open:
                    for (int i = 0; i < 4; i++) f[i] = new FingerPose(splayOpen[i], 4, 5, 3);
                    th = new ThumbPose(-0.72f, 0.66f, 0.22f, -6, 4, 4); break;
                case HandPose.Point:
                    f[0] = new FingerPose(-3, 3, 3, 2); f[1] = Curled; f[2] = Curled; f[3] = Curled;
                    th = new ThumbPose(-0.30f, 0.80f, 0.52f, 36, 40, 26); break;
                case HandPose.Victory:
                    f[0] = new FingerPose(-11, 3, 3, 2); f[1] = new FingerPose(7, 3, 3, 2); f[2] = Curled; f[3] = Curled;
                    th = new ThumbPose(-0.26f, 0.80f, 0.54f, 40, 42, 28); break;
                case HandPose.ThumbsUp:
                case HandPose.ThumbsDown:
                    for (int i = 0; i < 4; i++) f[i] = Curled;
                    th = new ThumbPose(-0.12f, 0.99f, 0.10f, 0, 2, 2); break;
                case HandPose.Pinch:
                    f[0] = new FingerPose(-4, 38, 42, 18); f[1] = new FingerPose(0, 22, 28, 14); f[2] = new FingerPose(5, 30, 34, 16); f[3] = new FingerPose(11, 36, 38, 18);
                    th = new ThumbPose(-0.62f, 0.58f, 0.52f, 14, 16, 12); break;
                default: // fist
                    for (int i = 0; i < 4; i++) f[i] = Curled;
                    th = new ThumbPose(-0.30f, 0.82f, 0.50f, 38, 42, 26); break;
            }
            var j = new Vec3[21];
            j[(int)Joint.Wrist] = new Vec3(0, 0, 0);
            const float D = (float)(Math.PI / 180);
            var normal = new Vec3(0, 0, 1);
            for (int i = 0; i < 4; i++)
            {
                var fp = f[i]; var len = Phalanx[i];
                float s = fp.Splay * D;
                var dir0 = new Vec3((float)Math.Sin(s), (float)Math.Cos(s), 0);       // finger direction in the palm plane
                Vec3 Dir(float flexDeg) { float a = flexDeg * D; return dir0 * (float)Math.Cos(a) + normal * (float)Math.Sin(a); }
                var mcp = new Vec3(Mcp[i].x, Mcp[i].y, 0);
                var pip = mcp + Dir(fp.Mcp) * len.p;
                var dip = pip + Dir(fp.Mcp + fp.Pip) * len.m;
                var tip = dip + Dir(fp.Mcp + fp.Pip + fp.Dip) * len.d;
                int b = 5 + i * 4;
                j[b] = mcp; j[b + 1] = pip; j[b + 2] = dip; j[b + 3] = tip;
            }
            // thumb: its own plane, base direction (Ax, Ay, Az), bending towards the palm centre / fingers
            var cmc = new Vec3(ThumbCmc.x, ThumbCmc.y, ThumbCmc.z);
            var t0 = Norm(new Vec3(th.Ax, th.Ay, th.Az));
            var target = Norm(new Vec3(0.85f, -0.05f, 0.55f));
            var bend = Norm(target - t0 * Dot(target, t0));
            Vec3 TDir(float flexDeg) { float a = flexDeg * D; return t0 * (float)Math.Cos(a) + bend * (float)Math.Sin(a); }
            var tm = cmc + TDir(th.Cmc) * ThumbLen.m;
            var ti = tm + TDir(th.Cmc + th.MpJ) * ThumbLen.p;
            var tt = ti + TDir(th.Cmc + th.MpJ + th.Ip) * ThumbLen.d;
            if (pose == HandPose.Pinch)
            {
                // close the pinch: thumb tip meets the index fingertip, IP joint follows
                var idx = j[(int)Joint.IndexTip];
                var meet = idx + new Vec3(-0.012f, -0.010f, 0.012f);
                ti = Vec3.Lerp(ti, meet, 0.45f) + new Vec3(-0.03f, -0.02f, 0);
                tt = meet;
            }
            j[(int)Joint.ThumbCmc] = cmc; j[(int)Joint.ThumbMcp] = tm; j[(int)Joint.ThumbIp] = ti; j[(int)Joint.ThumbTip] = tt;
            if (pose == HandPose.ThumbsDown)
            {
                // the same hand rolled 180° around the palm centre (thumb points down)
                var c = (j[0] + j[5] + j[9] + j[17]) * 0.25f;
                for (int k = 0; k < 21; k++) { var p = j[k] - c; j[k] = c + new Vec3(-p.X, -p.Y, p.Z); }
            }
            return j;
        }

        /// <summary>
        /// Landmarks for a pose in image coordinates: (u, v) = middle knuckle, size = wrist→middle-knuckle distance
        /// (same convention as <see cref="SimulatedHand"/>). Left hands are mirrored.
        /// </summary>
        public static HandLandmarks Create(float u, float v, HandPose pose, float size = 0.12f, Handedness hand = Handedness.Right, double time = 0)
        {
            var j = Joints(pose);
            float scale = size / 0.445f;
            var anchor = j[(int)Joint.MiddleMcp];
            var h = new HandLandmarks { Handedness = hand, Confidence = 0.95f, Time = time };
            float mx = hand == Handedness.Left ? -1 : 1;
            for (int k = 0; k < 21; k++)
            {
                var p = j[k] - anchor;
                h.Points[k] = new Vec3(u + mx * p.X * scale, v - p.Y * scale, -p.Z * scale); // image y down; MediaPipe z: smaller = closer
            }
            return h;
        }

        private static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static Vec3 Norm(Vec3 a) { float l = a.Length; return l < 1e-6f ? a : a * (1 / l); }
    }
}

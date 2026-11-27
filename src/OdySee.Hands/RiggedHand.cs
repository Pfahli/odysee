using System.Numerics;
using System.Text.Json;

namespace OdySee.Hands
{
    /// <summary>
    /// A rigged, skinned hand mesh loaded from a glTF binary (.glb) with the WebXR / OpenXR 25-joint hand skeleton
    /// (wrist, thumb-metacarpal … pinky-finger-tip). OdySee uses the W3C Immersive Web "generic-hand" model from
    /// webxr-input-profiles (MIT, © 2019 Amazon), the same rigged hand WebXR / three.js applications show.
    ///
    /// <see cref="Pose"/> retargets 21 MediaPipe-style landmarks onto the skeleton and skins the mesh on the CPU
    /// (linear blend skinning, 4 weights per vertex). The palm is treated as rigid; each finger bone is rotated so it points
    /// along the tracked bone while keeping the model's own bone lengths, so the mesh never stretches.
    /// </summary>
    public sealed class RiggedHand
    {
        public const int JointCount = 25;
        public static readonly string[] JointNames =
        {
            "wrist",
            "thumb-metacarpal", "thumb-phalanx-proximal", "thumb-phalanx-distal", "thumb-tip",
            "index-finger-metacarpal", "index-finger-phalanx-proximal", "index-finger-phalanx-intermediate", "index-finger-phalanx-distal", "index-finger-tip",
            "middle-finger-metacarpal", "middle-finger-phalanx-proximal", "middle-finger-phalanx-intermediate", "middle-finger-phalanx-distal", "middle-finger-tip",
            "ring-finger-metacarpal", "ring-finger-phalanx-proximal", "ring-finger-phalanx-intermediate", "ring-finger-phalanx-distal", "ring-finger-tip",
            "pinky-finger-metacarpal", "pinky-finger-phalanx-proximal", "pinky-finger-phalanx-intermediate", "pinky-finger-phalanx-distal", "pinky-finger-tip",
        };

        public Handedness Side { get; private set; }
        public Vector3[] Positions { get; private set; }
        public Vector3[] Normals { get; private set; }
        public int[] Indices { get; private set; }
        /// <summary>Joint bind positions (model space, metres), in <see cref="JointNames"/> order.</summary>
        public Vector3[] BindJoints { get; } = new Vector3[JointCount];
        private byte[] _joints;   // 4 per vertex, indices into JointNames
        private float[] _weights; // 4 per vertex

        // ------------------------------------------------------------------ loading
        /// <summary>Default model files: "HandModel/right.glb" / "left.glb" next to the application.</summary>
        public static string DefaultPath(Handedness side) =>
            Path.Combine(AppContext.BaseDirectory, "HandModel", side == Handedness.Left ? "left.glb" : "right.glb");

        private static readonly Dictionary<Handedness, RiggedHand> Cache = new Dictionary<Handedness, RiggedHand>();

        /// <summary>The bundled model for a side (cached), or null when the file is missing.</summary>
        public static RiggedHand Default(Handedness side)
        {
            side = side == Handedness.Left ? Handedness.Left : Handedness.Right;
            lock (Cache)
            {
                if (Cache.TryGetValue(side, out var h)) return h;
                string p = DefaultPath(side);
                h = File.Exists(p) ? LoadGlb(File.ReadAllBytes(p), side) : null;
                Cache[side] = h;
                return h;
            }
        }

        public static RiggedHand LoadGlb(byte[] glb, Handedness side)
        {
            if (glb.Length < 28 || BitConverter.ToUInt32(glb, 0) != 0x46546C67) throw new InvalidDataException("not a glTF binary");
            int jsonLen = BitConverter.ToInt32(glb, 12);
            using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(glb, 20, jsonLen));
            int binStart = 20 + jsonLen + 8;
            var root = doc.RootElement;
            if (root.TryGetProperty("extensionsRequired", out _)) throw new NotSupportedException("compressed glTF (extensionsRequired) is not supported");

            var nodes = root.GetProperty("nodes");
            var skin = root.GetProperty("skins")[0];
            var prim = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
            var attr = prim.GetProperty("attributes");

            var h = new RiggedHand { Side = side };
            h.Positions = ReadVec3(root, glb, binStart, attr.GetProperty("POSITION").GetInt32());
            h.Normals = ReadVec3(root, glb, binStart, attr.GetProperty("NORMAL").GetInt32());
            h.Indices = ReadScalars(root, glb, binStart, prim.GetProperty("indices").GetInt32()).Select(f => (int)f).ToArray();
            var j = ReadScalars(root, glb, binStart, attr.GetProperty("JOINTS_0").GetInt32());
            var w = ReadScalars(root, glb, binStart, attr.GetProperty("WEIGHTS_0").GetInt32());

            // skin joint slot → our joint index (by name)
            var skinJoints = skin.GetProperty("joints").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            var slot = new int[skinJoints.Length];
            for (int s = 0; s < skinJoints.Length; s++)
            {
                string name = nodes[skinJoints[s]].TryGetProperty("name", out var n) ? n.GetString() : "";
                int k = Array.FindIndex(JointNames, x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));
                if (k < 0) throw new InvalidDataException("unknown hand joint " + name);
                slot[s] = k;
            }
            // bind positions = translation of inverse(inverse bind matrix); glTF column-major == System.Numerics row-vector order
            var ibm = ReadScalars(root, glb, binStart, skin.GetProperty("inverseBindMatrices").GetInt32());
            for (int s = 0; s < skinJoints.Length; s++)
            {
                int o = s * 16;
                var m = new Matrix4x4(ibm[o], ibm[o + 1], ibm[o + 2], ibm[o + 3], ibm[o + 4], ibm[o + 5], ibm[o + 6], ibm[o + 7],
                                      ibm[o + 8], ibm[o + 9], ibm[o + 10], ibm[o + 11], ibm[o + 12], ibm[o + 13], ibm[o + 14], ibm[o + 15]);
                Matrix4x4.Invert(m, out var bind);
                h.BindJoints[slot[s]] = bind.Translation;
            }
            int nv = h.Positions.Length;
            h._joints = new byte[nv * 4]; h._weights = new float[nv * 4];
            for (int i = 0; i < nv * 4; i++) { h._joints[i] = (byte)slot[(int)j[i]]; h._weights[i] = w[i]; }
            return h;
        }

        private static float[] ReadScalars(JsonElement root, byte[] glb, int binStart, int accessor)
        {
            var a = root.GetProperty("accessors")[accessor];
            var bv = root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
            int count = a.GetProperty("count").GetInt32();
            int comps = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, var t => throw new NotSupportedException(t) };
            int ct = a.GetProperty("componentType").GetInt32();
            int csize = ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new NotSupportedException("component " + ct) };
            bool norm = a.TryGetProperty("normalized", out var nz) && nz.GetBoolean();
            int start = binStart + (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : comps * csize;
            var r = new float[count * comps];
            for (int i = 0; i < count; i++)
                for (int c = 0; c < comps; c++)
                {
                    int o = start + i * stride + c * csize;
                    r[i * comps + c] = ct switch
                    {
                        5126 => BitConverter.ToSingle(glb, o),
                        5121 => norm ? glb[o] / 255f : glb[o],
                        5123 => norm ? BitConverter.ToUInt16(glb, o) / 65535f : BitConverter.ToUInt16(glb, o),
                        5125 => BitConverter.ToUInt32(glb, o),
                        5120 => norm ? Math.Max((sbyte)glb[o] / 127f, -1) : (sbyte)glb[o],
                        _ => norm ? Math.Max(BitConverter.ToInt16(glb, o) / 32767f, -1) : BitConverter.ToInt16(glb, o),
                    };
                }
            return r;
        }

        private static Vector3[] ReadVec3(JsonElement root, byte[] glb, int binStart, int accessor)
        {
            var f = ReadScalars(root, glb, binStart, accessor);
            var r = new Vector3[f.Length / 3];
            for (int i = 0; i < r.Length; i++) r[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
            return r;
        }

        // ------------------------------------------------------------------ retargeting
        // MediaPipe chains → WebXR joint indices. Fingers: MCP, PIP, DIP, TIP drive proximal … tip; thumb: CMC, MCP, IP, TIP.
        private static readonly (int mp, int xr)[] Chains = { (1, 1), (5, 6), (9, 11), (13, 16), (17, 21) };

        /// <summary>
        /// Converts landmarks (image coordinates: x right, y down, z smaller = closer) into the model's frame:
        /// right-handed, y up, z towards the viewer, in metres, sized like the model.
        /// </summary>
        public Vector3[] LandmarksToModelSpace(HandLandmarks h)
        {
            var q = new Vector3[HandLandmarks.Count];
            for (int i = 0; i < q.Length; i++) q[i] = new Vector3(h.Points[i].X, -h.Points[i].Y, -h.Points[i].Z);
            float target = Vector3.Distance(BindJoints[11], BindJoints[0]);   // wrist → middle knuckle in the model
            float have = Vector3.Distance(q[9], q[0]);
            float s = have > 1e-6f ? target / have : 1;
            for (int i = 0; i < q.Length; i++) q[i] *= s;
            return q;
        }

        /// <summary>Per-joint skinning transforms (row-vector convention: v' = v · M) for the given landmarks.</summary>
        public Matrix4x4[] SkinMatrices(HandLandmarks h)
        {
            var q = LandmarksToModelSpace(h);
            var b = BindJoints;
            var bindPalm = PalmFrame(b[0], b[6], b[11], b[21], out var bindLat, out var bindNrm);
            var tgtPalm = PalmFrame(q[0], q[5], q[9], q[17], out var tgtLat, out var tgtNrm);
            var rPalm = Matrix4x4.Transpose(bindPalm) * tgtPalm;
            Vector3 Palm(Vector3 v) => Vector3.Transform(v - b[0], rPalm) + q[0];

            var m = new Matrix4x4[JointCount];
            m[0] = Rigid(b[0], rPalm, q[0]);
            for (int f = 1; f <= 4; f++) { int meta = Chains[f].xr - 1; m[meta] = Rigid(b[meta], rPalm, Palm(b[meta])); }

            for (int f = 0; f < 5; f++)
            {
                var (mp, xr) = Chains[f];
                bool thumb = f == 0;
                // twist reference: fingers flex about the palm's lateral axis, the thumb roughly about the palm normal
                var refB = thumb ? bindNrm : bindLat; var refT = thumb ? tgtNrm : tgtLat;
                var pos = Palm(b[xr]);
                Matrix4x4 last = rPalm;
                for (int k = 0; k < 3; k++)
                {
                    int j = xr + k;
                    var bindDir = Vector3.Normalize(b[j + 1] - b[j]);
                    var tDir = q[mp + k + 1] - q[mp + k];
                    tDir = tDir.LengthSquared() > 1e-12f ? Vector3.Normalize(tDir) : Vector3.Transform(bindDir, last);
                    var rot = Matrix4x4.Transpose(BoneFrame(bindDir, refB)) * BoneFrame(tDir, refT);
                    m[j] = Rigid(b[j], rot, pos);
                    pos += tDir * Vector3.Distance(b[j + 1], b[j]);
                    last = rot;
                }
                m[xr + 3] = Rigid(b[xr + 3], last, pos); // tip follows the distal bone
            }
            return m;
        }

        /// <summary>Skins the mesh for the landmarks. Returns posed positions and normals (model space, y up, z towards viewer).</summary>
        public (Vector3[] positions, Vector3[] normals) Pose(HandLandmarks h)
        {
            var m = SkinMatrices(h);
            int n = Positions.Length;
            var p = new Vector3[n]; var nr = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 acc = default, accN = default;
                for (int k = 0; k < 4; k++)
                {
                    float w = _weights[i * 4 + k]; if (w <= 0) continue;
                    var mj = m[_joints[i * 4 + k]];
                    acc += Vector3.Transform(Positions[i], mj) * w;
                    accN += Vector3.TransformNormal(Normals[i], mj) * w;
                }
                p[i] = acc; nr[i] = accN.LengthSquared() > 0 ? Vector3.Normalize(accN) : Normals[i];
            }
            return (p, nr);
        }

        /// <summary>Rotation about the bind joint position, then moved to the target position.</summary>
        private static Matrix4x4 Rigid(Vector3 bindPos, Matrix4x4 rot, Vector3 target) =>
            Matrix4x4.CreateTranslation(-bindPos) * rot * Matrix4x4.CreateTranslation(target);

        /// <summary>Orthonormal palm frame (rows: towards middle knuckle, lateral index→pinky, palm normal).</summary>
        private static Matrix4x4 PalmFrame(Vector3 wrist, Vector3 index, Vector3 middle, Vector3 pinky, out Vector3 lateral, out Vector3 normal)
        {
            var x = Vector3.Normalize(middle - wrist);
            var lat = pinky - index; lat -= Vector3.Dot(lat, x) * x; lateral = Vector3.Normalize(lat);
            normal = Vector3.Cross(x, lateral);
            return Rows(x, lateral, normal);
        }

        private static Matrix4x4 BoneFrame(Vector3 dir, Vector3 reference)
        {
            var side = reference - Vector3.Dot(reference, dir) * dir;
            if (side.LengthSquared() < 1e-8f) side = Math.Abs(dir.X) < 0.9f ? Vector3.Cross(dir, Vector3.UnitX) : Vector3.Cross(dir, Vector3.UnitY);
            side = Vector3.Normalize(side);
            return Rows(dir, side, Vector3.Cross(dir, side));
        }

        private static Matrix4x4 Rows(Vector3 a, Vector3 b, Vector3 c) =>
            new Matrix4x4(a.X, a.Y, a.Z, 0, b.X, b.Y, b.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
    }
}

using OdySee.Camera;

namespace OdySee.Hands
{
    public readonly struct Vec3
    {
        public readonly float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
        public float Length2D => MathF.Sqrt(X * X + Y * Y);
        public static Vec3 Lerp(Vec3 a, Vec3 b, float t) => a + (b - a) * t;
        public override string ToString() => $"({X:0.000}, {Y:0.000}, {Z:0.000})";
    }

    /// <summary>The 21 hand joints in MediaPipe order (the de-facto standard most hand-landmark models emit).</summary>
    public enum Joint
    {
        Wrist = 0,
        ThumbCmc = 1, ThumbMcp = 2, ThumbIp = 3, ThumbTip = 4,
        IndexMcp = 5, IndexPip = 6, IndexDip = 7, IndexTip = 8,
        MiddleMcp = 9, MiddlePip = 10, MiddleDip = 11, MiddleTip = 12,
        RingMcp = 13, RingPip = 14, RingDip = 15, RingTip = 16,
        PinkyMcp = 17, PinkyPip = 18, PinkyDip = 19, PinkyTip = 20,
    }

    public enum Handedness { Unknown, Left, Right }

    /// <summary>
    /// One detected hand in one image. X/Y are normalised image coordinates (0..1, origin top-left, camera's view, not mirrored);
    /// Z is model-relative depth (smaller = closer), or metric camera depth after stereo triangulation.
    /// </summary>
    public sealed class HandLandmarks
    {
        public const int Count = 21;
        public Vec3[] Points { get; } = new Vec3[Count];
        public float Confidence { get; set; } = 1f;
        public Handedness Handedness { get; set; }
        /// <summary>Capture time in seconds (monotonic).</summary>
        public double Time { get; set; }

        public Vec3 this[Joint j] { get => Points[(int)j]; set => Points[(int)j] = value; }

        /// <summary>Hand size reference: wrist → middle-finger knuckle, robust to finger pose.</summary>
        public float Scale => (this[Joint.MiddleMcp] - this[Joint.Wrist]).Length2D;
    }

    /// <summary>Anything that turns camera frames into hand landmarks (an ONNX model, Leia's tracker, a simulator …).</summary>
    public interface IHandLandmarkSource : IDisposable
    {
        string Name { get; }
        bool IsReady { get; }
        string NotReadyReason { get; }
        /// <summary>Detects hands in one frame. For the Odyssey's stereo frame, implementations may use the left half only, or both halves.</summary>
        IReadOnlyList<HandLandmarks> Detect(CameraFrame frame, double timeSeconds);
    }
}

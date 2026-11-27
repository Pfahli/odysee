using System;
using System.Numerics;

namespace OdySee.Glasses
{
    /// <summary>
    /// Head pose in the RUB frame (x right, y up, z backwards = towards the viewer), relative to the recentred rest pose.
    /// Orientation for 3DoF sources (glasses IMU), plus position for 6DoF sources (OpenTrack / webcam face tracking).
    /// </summary>
    public readonly struct HeadPose
    {
        public readonly Quaternion Orientation;
        /// <summary>Position in millimetres (valid when <see cref="HasPosition"/>).</summary>
        public readonly Vector3 PositionMm;
        public readonly bool HasOrientation, HasPosition;
        public readonly double Time;

        public HeadPose(Quaternion q, bool hasOrientation, Vector3 posMm, bool hasPosition, double time)
        { Orientation = q; HasOrientation = hasOrientation; PositionMm = posMm; HasPosition = hasPosition; Time = time; }

        public static HeadPose None => new HeadPose(Quaternion.Identity, false, Vector3.Zero, false, 0);

        /// <summary>Yaw (left positive), pitch (up positive), roll in degrees, derived from the orientation.</summary>
        public (double yaw, double pitch, double roll) Euler()
        {
            var f = Vector3.Transform(new Vector3(0, 0, -1), Orientation);   // forward
            var u = Vector3.Transform(new Vector3(0, 1, 0), Orientation);    // up
            double yaw = Math.Atan2(-f.X, -f.Z) * 180 / Math.PI;
            double pitch = Math.Asin(Math.Clamp(f.Y, -1f, 1f)) * 180 / Math.PI;
            var r = Vector3.Transform(new Vector3(1, 0, 0), Orientation);
            double roll = Math.Atan2(r.Y, u.Y) * 180 / Math.PI;
            return (yaw, pitch, roll);
        }

        public override string ToString()
        {
            var (y, p, r) = Euler();
            return (HasOrientation ? $"yaw {y:0.0}° pitch {p:0.0}° roll {r:0.0}°" : "no orientation") + (HasPosition ? $" · pos {PositionMm.X:0},{PositionMm.Y:0},{PositionMm.Z:0} mm" : "");
        }
    }

    /// <summary>A head-pose source: glasses IMU (3DoF), OpenTrack UDP (6DoF), simulator …</summary>
    public interface IHeadPoseSource : IDisposable
    {
        string Name { get; }
        bool IsAvailable { get; }
        string Status { get; }
        /// <summary>Degrees of freedom the source can deliver: 3 (orientation) or 6 (orientation + position).</summary>
        int Dof { get; }
        HeadPose Current { get; }
        /// <summary>Makes the current pose the rest pose.</summary>
        void Recenter();
    }

    /// <summary>
    /// 6-axis orientation fusion (Mahony complementary filter): gyro integration with accelerometer gravity correction
    /// for pitch/roll; yaw is gyro-only (drifts slowly, recenter fixes it). Gyro bias is estimated while the device is
    /// still during the first second. Frame: RUB; gyro in rad/s, accel in m/s² (≈ +9.81 on y when upright and still).
    /// </summary>
    public sealed class OrientationFusion
    {
        public float Kp { get; set; } = 1.0f;
        public double BiasCalibrationSeconds { get; set; } = 1.0;
        public Quaternion Orientation { get; private set; } = Quaternion.Identity;
        public Vector3 GyroBias { get; private set; }
        public bool Calibrated { get; private set; }

        private double _lastT = double.NaN, _calStart = double.NaN;
        private Vector3 _biasSum; private int _biasN;

        public void Reset() { Orientation = Quaternion.Identity; _lastT = double.NaN; _calStart = double.NaN; _firstT = double.NaN; _emaInit = false; _stillFor = 0; _biasSum = Vector3.Zero; _biasN = 0; Calibrated = BiasCalibrationSeconds <= 0; }

        public OrientationFusion() { Calibrated = false; }

        /// <summary>Calibration only uses still samples; after this long it takes the average anyway (glasses worn, never still).</summary>
        public double MaxCalibrationSeconds { get; set; } = 4.0;
        /// <summary>Re-estimate the gyro bias whenever the sensor is steady (fixes a bias learned while the head moved).</summary>
        public bool AdaptiveBias { get; set; } = true;
        public double BiasTimeConstant { get; set; } = 3.0;   // s
        public float StillNoise { get; set; } = 0.012f;       // rad/s, std of the gyro over ~0.3 s
        public float MaxBiasCorrection { get; set; } = 0.04f; // rad/s (2.3 °/s): faster rotation is real motion
        private Vector3 _ema, _emaVarV; private double _stillFor, _firstT = double.NaN; private bool _emaInit;

        public void Update(Vector3 gyro, Vector3 accel, double t)
        {
            double dtRaw = double.IsNaN(_lastT) ? 0 : t - _lastT;
            UpdateStillness(gyro, dtRaw);
            if (!Calibrated)
            {
                if (double.IsNaN(_firstT)) _firstT = t;
                if (double.IsNaN(_calStart)) _calStart = t;
                bool moving = _emaInit && (gyro - _ema).Length() > 4 * StillNoise;
                if (moving && t - _firstT < MaxCalibrationSeconds) { _calStart = t; _biasSum = Vector3.Zero; _biasN = 0; } // restart on motion
                _biasSum += gyro; _biasN++;
                if (t - _calStart >= BiasCalibrationSeconds || t - _firstT >= MaxCalibrationSeconds) { GyroBias = _biasSum / Math.Max(1, _biasN); Calibrated = true; }
                AlignToGravity(accel);
                _lastT = t;
                return;
            }
            double dt = dtRaw; _lastT = t;
            if (dt <= 0 || dt > 0.2) return;
            if (AdaptiveBias && _stillFor > 0.5)
            {
                var err = _ema - GyroBias;
                if (err.Length() < MaxBiasCorrection) GyroBias += err * (float)Math.Min(1, dt / BiasTimeConstant);
            }
            var w = gyro - GyroBias;
            float an = accel.Length();
            if (an > 7 && an < 12.5) // only trust gravity when not accelerating hard
            {
                var a = accel / an;
                var v = Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(Orientation)); // predicted "up" in the body frame
                w += Kp * Vector3.Cross(a, v);
            }
            float angle = w.Length() * (float)dt;
            if (angle > 1e-9f) Orientation = Quaternion.Normalize(Orientation * Quaternion.CreateFromAxisAngle(w / w.Length(), angle));
        }

        /// <summary>Running mean/variance of the raw gyro (~0.3 s); "still" when the variance stays low.</summary>
        private void UpdateStillness(Vector3 gyro, double dt)
        {
            if (!_emaInit) { _ema = gyro; _emaVarV = Vector3.Zero; _emaInit = true; return; }
            if (dt <= 0 || dt > 0.2) return;
            float k = (float)Math.Min(1, dt / 0.3);
            var d = gyro - _ema;
            _ema += d * k;
            _emaVarV += (d * d - _emaVarV) * k;
            float std = MathF.Sqrt(_emaVarV.X + _emaVarV.Y + _emaVarV.Z);
            _stillFor = std < StillNoise ? _stillFor + dt : 0;
        }

        /// <summary>Sets pitch/roll from gravity (yaw kept).</summary>
        private void AlignToGravity(Vector3 accel)
        {
            float an = accel.Length(); if (an < 1e-3f) return;
            var a = accel / an; // measured "up" in the body frame
            // rotation that takes body "up" (a) to world up: q * a = Y  → orientation = from a to Y
            var axis = Vector3.Cross(a, Vector3.UnitY); float s = axis.Length(), c = Vector3.Dot(a, Vector3.UnitY);
            Orientation = s < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using OdySee.Hands;

namespace OdySee.HubApp
{
    /// <summary>
    /// Draws a hand (21 landmarks) as a solid silhouette: palm polygon plus tapered finger segments with real widths,
    /// painted far-to-near so curled fingers lie in front of the palm. Used for the gesture illustrations.
    /// </summary>
    public static class HandArt
    {
        public static readonly Color Fill = Color.FromRgb(0x17, 0x44, 0x4E), Edge = Color.FromRgb(0x00, 0xE5, 0xF0);

        /// <summary>
        /// Draws the hand into the given box (fit, centred): the rigged 3D hand model (WebXR generic hand, retargeted to the
        /// landmarks) when it is installed, otherwise the flat silhouette. <paramref name="mirror"/> shows the other hand.
        /// </summary>
        public static void Draw(Canvas canvas, HandLandmarks h, Rect box, bool mirror = false, double edgePx = 1.4, Color? fill = null, Color? edge = null)
        {
            var src = h;
            if (mirror)
            {
                src = new HandLandmarks { Handedness = h.Handedness == Handedness.Left ? Handedness.Right : Handedness.Left, Confidence = h.Confidence, Time = h.Time };
                for (int i = 0; i < HandLandmarks.Count; i++) src.Points[i] = new Vec3(1 - h.Points[i].X, h.Points[i].Y, h.Points[i].Z);
            }
            // pick the mesh by the landmarks geometry (which way the fingers flex), not the label: tracker labels are often mirrored
            var rig = RiggedHand.Default(HandChirality.Resolve(src));
            if (rig == null) { DrawSilhouette(canvas, h, box, mirror, edgePx, fill, edge); return; }
            var vp = Render3D(rig, src, box.Width, box.Height, fill);
            Canvas.SetLeft(vp, box.X); Canvas.SetTop(vp, box.Y);
            canvas.Children.Add(vp);
        }

        /// <summary>The rigged hand, skinned to the landmarks, as a lit 3D view (orthographic camera, fitted to the box).</summary>
        public static Viewport3D Render3D(RiggedHand rig, HandLandmarks h, double width, double height, Color? color = null)
        {
            var (pos, nrm) = rig.Pose(h);
            var mesh = new MeshGeometry3D();
            var pc = new Point3DCollection(pos.Length); var nc = new Vector3DCollection(pos.Length);
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < pos.Length; i++)
            {
                var p = pos[i]; pc.Add(new Point3D(p.X, p.Y, p.Z)); nc.Add(new Vector3D(nrm[i].X, nrm[i].Y, nrm[i].Z));
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
            }
            var ic = new Int32Collection(rig.Indices);
            mesh.Positions = pc; mesh.Normals = nc; mesh.TriangleIndices = ic; mesh.Freeze();
            var c = color ?? Color.FromRgb(0x1E, 0x8E, 0x9C);
            var mat = new MaterialGroup();
            mat.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
            mat.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), 24));
            mat.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(0x18, c.R, c.G, c.B))));
            mat.Freeze();
            var model = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Color.FromRgb(0x22, 0x28, 0x2E)));
            group.Children.Add(new DirectionalLight(Color.FromRgb(0xD0, 0xD6, 0xDC), new Vector3D(-0.45, -0.6, -0.65)));
            group.Children.Add(new DirectionalLight(Color.FromRgb(0x40, 0x58, 0x60), new Vector3D(0.6, 0.4, -0.5)));
            group.Children.Add(model);
            double w = (maxX - minX) * 1.08, hh = (maxY - minY) * 1.08, aspect = width / Math.Max(1, height);
            var cam = new OrthographicCamera(new Point3D((minX + maxX) / 2, (minY + maxY) / 2, maxZ + 1), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), Math.Max(w, hh * aspect))
            { NearPlaneDistance = 0.01, FarPlaneDistance = 10 };
            var vp = new Viewport3D { Width = width, Height = height, Camera = cam, ClipToBounds = true, IsHitTestVisible = false };
            vp.Children.Add(new ModelVisual3D { Content = group });
            return vp;
        }

        /// <summary>Flat silhouette fallback (palm polygon plus tapered finger segments) when the 3D model is not available.</summary>
        public static void DrawSilhouette(Canvas canvas, HandLandmarks h, Rect box, bool mirror = false, double edgePx = 1.4, Color? fill = null, Color? edge = null)
        {
            var pts = h.Points;
            double hl = Dist(pts[(int)Joint.Wrist], pts[(int)Joint.MiddleMcp]) / 0.445; // hand length in landmark units
            double pad = hl * 0.06;
            double minX = pts.Min(p => p.X) - pad, maxX = pts.Max(p => p.X) + pad, minY = pts.Min(p => p.Y) - pad, maxY = pts.Max(p => p.Y) + pad;
            double s = Math.Min(box.Width / (maxX - minX), box.Height / (maxY - minY));
            double ox = box.X + (box.Width - (maxX - minX) * s) / 2, oy = box.Y + (box.Height - (maxY - minY) * s) / 2;
            Point P(Vec3 v) { double x = (v.X - minX) * s; if (mirror) x = (maxX - minX) * s - x; return new Point(ox + x, oy + (v.Y - minY) * s); }
            double W(float frac) => frac * hl * s;
            var fillB = new SolidColorBrush(fill ?? Fill); var edgeB = new SolidColorBrush(edge ?? Edge);
            fillB.Freeze(); edgeB.Freeze();

            // palm: wrist corners, thumb base, knuckles (rounded)
            var w = pts[(int)Joint.Wrist]; var across = pts[(int)Joint.PinkyMcp] - pts[(int)Joint.IndexMcp];
            float al = across.Length2D; var ax = al > 1e-6f ? across * (1f / al) : new Vec3(1, 0, 0);
            var wristThumb = w + ax * (float)(-0.085 * hl); var wristPinky = w + ax * (float)(0.095 * hl);
            var palm = new Polygon { Fill = fillB, Stroke = edgeB, StrokeThickness = edgePx, StrokeLineJoin = PenLineJoin.Round };
            foreach (var v in new[] { wristThumb, pts[(int)Joint.ThumbCmc], pts[(int)Joint.ThumbMcp], pts[(int)Joint.IndexMcp], pts[(int)Joint.MiddleMcp], pts[(int)Joint.RingMcp], pts[(int)Joint.PinkyMcp], wristPinky })
                palm.Points.Add(P(v));
            // fill the knuckle line generously so fingers grow out of a solid palm
            var knuckles = new Polyline { Stroke = fillB, StrokeThickness = W(0.07f), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            foreach (var j in new[] { Joint.ThumbMcp, Joint.IndexMcp, Joint.MiddleMcp, Joint.RingMcp, Joint.PinkyMcp }) knuckles.Points.Add(P(pts[(int)j]));
            canvas.Children.Add(palm);

            // finger segments, far → near (MediaPipe z: smaller = closer)
            var segs = new List<(Vec3 a, Vec3 b, double width)>();
            Joint[][] chains =
            {
                new[] { Joint.IndexMcp, Joint.IndexPip, Joint.IndexDip, Joint.IndexTip },
                new[] { Joint.MiddleMcp, Joint.MiddlePip, Joint.MiddleDip, Joint.MiddleTip },
                new[] { Joint.RingMcp, Joint.RingPip, Joint.RingDip, Joint.RingTip },
                new[] { Joint.PinkyMcp, Joint.PinkyPip, Joint.PinkyDip, Joint.PinkyTip },
                new[] { Joint.ThumbCmc, Joint.ThumbMcp, Joint.ThumbIp, Joint.ThumbTip },
            };
            double[] taper = { 1.0, 0.92, 0.84 };
            for (int f = 0; f < 5; f++)
                for (int k = 0; k < 3; k++)
                    segs.Add((pts[(int)chains[f][k]], pts[(int)chains[f][k + 1]], W(HandKinematics.Width[f]) * taper[k] * (f == 4 && k == 0 ? 1.2 : 1)));
            canvas.Children.Add(knuckles);
            foreach (var (a, b, width) in segs.OrderByDescending(x => (x.a.Z + x.b.Z) / 2))
            {
                var p1 = P(a); var p2 = P(b);
                canvas.Children.Add(new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = edgeB, StrokeThickness = width + 2 * edgePx, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                canvas.Children.Add(new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = fillB, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            }
        }

        private static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        /// <summary>Renders all poses on one sheet (PNG) for checking the model.</summary>
        public static void RenderSheet(string file)
        {
            var poses = new[] { HandPose.Open, HandPose.Fist, HandPose.Point, HandPose.Victory, HandPose.ThumbsUp, HandPose.ThumbsDown, HandPose.Pinch };
            const int cell = 220;
            var canvas = new Canvas { Width = cell * poses.Length, Height = cell * 2 + 30, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x11)) };
            for (int i = 0; i < poses.Length; i++)
            {
                var h = HandKinematics.Create(0.5f, 0.5f, poses[i]);
                Draw(canvas, h, new Rect(i * cell + 15, 15, cell - 30, cell - 30), edgePx: 2);
                Draw(canvas, h, new Rect(i * cell + 15, cell + 15, cell - 30, cell - 30), mirror: true, edgePx: 2);
                var cls = HandPoseClassifier.Classify(h);
                var t = new TextBlock { Text = poses[i] + (cls == poses[i] ? "  ✓" : "  → " + cls), Foreground = cls == poses[i] ? Brushes.White : Brushes.OrangeRed, FontSize = 14 };
                Canvas.SetLeft(t, i * cell + 15); Canvas.SetTop(t, cell * 2); canvas.Children.Add(t);
            }
            canvas.Measure(new Size(canvas.Width, canvas.Height)); canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
            var rtb = new RenderTargetBitmap((int)canvas.Width, (int)canvas.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(canvas);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = System.IO.File.Create(file); enc.Save(fs);
        }
    }
}

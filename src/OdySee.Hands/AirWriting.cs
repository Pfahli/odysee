namespace OdySee.Hands
{
    /// <summary>A stroke point in user space (normalised 0..1, x mirrored when the camera faces the user, y down).</summary>
    public readonly struct InkPoint
    {
        public readonly float X, Y;
        public InkPoint(float x, float y) { X = x; Y = y; }
    }

    /// <summary>
    /// Writing in the air with the index finger, like handwriting input on a phone:
    /// pointing pose (index finger only) = pen down, any other pose = pen up. After <see cref="CommitDelay"/> without
    /// writing the strokes form a word and <see cref="WordCompleted"/> fires (recognition happens outside, e.g.
    /// <see cref="WindowsInkRecognizer"/>). The fingertip is smoothed with a 1€ filter.
    /// </summary>
    public sealed class AirWriter
    {
        public bool Mirror { get; set; } = true;
        public double CommitDelay { get; set; } = 1.0;
        public int MinStrokePoints { get; set; } = 3;
        /// <summary>Minimum fingertip travel between stored points (normalised units).</summary>
        public float MinStep { get; set; } = 0.002f;

        public event Action<List<List<InkPoint>>> WordCompleted;
        public IReadOnlyList<List<InkPoint>> Strokes => _strokes;
        public List<InkPoint> CurrentStroke => _current;
        public bool PenDown => _current != null;

        private readonly List<List<InkPoint>> _strokes = new List<List<InkPoint>>();
        private List<InkPoint> _current;
        private double _lastInk = double.NaN;
        private readonly OneEuroFilter _fx = new OneEuroFilter(2.0, 0.05), _fy = new OneEuroFilter(2.0, 0.05);

        public void Clear() { _strokes.Clear(); _current = null; _lastInk = double.NaN; _fx.Reset(); _fy.Reset(); }

        public void Process(HandLandmarks hand, HandPose pose, double t)
        {
            bool down = hand != null && pose == HandPose.Point;
            if (down)
            {
                var tip = hand[Joint.IndexTip];
                float x = (float)_fx.Filter(Mirror ? 1 - tip.X : tip.X, t), y = (float)_fy.Filter(tip.Y, t);
                if (_current == null) { _current = new List<InkPoint>(); }
                var last = _current.Count > 0 ? _current[_current.Count - 1] : default;
                if (_current.Count == 0 || Math.Abs(x - last.X) + Math.Abs(y - last.Y) >= MinStep) _current.Add(new InkPoint(x, y));
                _lastInk = t;
                return;
            }
            if (_current != null)
            {
                if (_current.Count >= MinStrokePoints) _strokes.Add(_current);
                _current = null; _fx.Reset(); _fy.Reset();
            }
            if (_strokes.Count > 0 && !double.IsNaN(_lastInk) && t - _lastInk >= CommitDelay)
            {
                var word = _strokes.Select(s => new List<InkPoint>(s)).ToList();
                _strokes.Clear(); _lastInk = double.NaN;
                WordCompleted?.Invoke(word);
            }
        }
    }

    /// <summary>
    /// Handwriting recognition with the recognizers built into Windows (Tablet PC ink platform, InkObj.dll; offline, any
    /// installed handwriting language). Late-bound COM: msinkaut.InkObject → CreateStroke(packets) →
    /// InkRecognizerContext.Recognize → alternates.
    /// </summary>
    public sealed class WindowsInkRecognizer
    {
        public bool IsAvailable { get; }
        public string Status { get; }
        public IReadOnlyList<string> Recognizers { get; } = Array.Empty<string>();
        /// <summary>Index into <see cref="Recognizers"/>; -1 = Windows default for the input language.</summary>
        public int RecognizerIndex { get; set; } = -1;

        public WindowsInkRecognizer()
        {
            try
            {
                var t = Type.GetTypeFromProgID("msinkaut.InkRecognizers");
                if (t == null) { Status = "Windows ink platform not installed"; return; }
                dynamic recs = Activator.CreateInstance(t);
                var names = new List<string>();
                for (int i = 0; i < (int)recs.Count; i++)
                {
                    dynamic r = recs.Item(i);
                    if (((int)r.Capabilities & 2) == 0 || ((string)r.Name).IndexOf("Gesture", StringComparison.OrdinalIgnoreCase) < 0) names.Add((string)r.Name);
                }
                Recognizers = names;
                IsAvailable = names.Count > 0;
                Status = IsAvailable ? string.Join(", ", names) : "no handwriting recognizer installed (Windows Settings → Time & language → Language → handwriting)";
            }
            catch (Exception ex) { Status = ex.Message; }
        }

        /// <summary>Recognises strokes (user-space points) and returns alternates, best first.</summary>
        public List<string> Recognize(IReadOnlyList<List<InkPoint>> strokes, int maxAlternates = 5)
        {
            var result = new List<string>();
            if (!IsAvailable || strokes == null || strokes.Count == 0) return result;
            // scale the word to a natural handwriting size: ~12 mm letter height in HIMETRIC (0.01 mm)
            float minX = strokes.SelectMany(s => s).Min(p => p.X), maxX = strokes.SelectMany(s => s).Max(p => p.X);
            float minY = strokes.SelectMany(s => s).Min(p => p.Y), maxY = strokes.SelectMany(s => s).Max(p => p.Y);
            float h = Math.Max(1e-4f, maxY - minY), w = Math.Max(1e-4f, maxX - minX);
            float scale = 1200f / Math.Max(h, w / 6f);
            dynamic ink = Activator.CreateInstance(Type.GetTypeFromProgID("msinkaut.InkObject"));
            foreach (var s in strokes)
            {
                var packets = new int[s.Count * 2];
                for (int i = 0; i < s.Count; i++) { packets[2 * i] = (int)((s[i].X - minX) * scale); packets[2 * i + 1] = (int)((s[i].Y - minY) * scale); }
                ink.CreateStroke(packets, null);
            }
            dynamic ctx;
            if (RecognizerIndex >= 0)
            {
                dynamic recs = Activator.CreateInstance(Type.GetTypeFromProgID("msinkaut.InkRecognizers"));
                dynamic chosen = null; int n = 0;
                for (int i = 0; i < (int)recs.Count; i++)
                {
                    dynamic r = recs.Item(i);
                    if (((string)r.Name).IndexOf("Gesture", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n++ == RecognizerIndex) { chosen = r; break; }
                }
                ctx = chosen != null ? chosen.CreateRecognizerContext() : Activator.CreateInstance(Type.GetTypeFromProgID("msinkaut.InkRecognizerContext"));
            }
            else ctx = Activator.CreateInstance(Type.GetTypeFromProgID("msinkaut.InkRecognizerContext"));
            ctx.Strokes = ink.Strokes;
            int status = 0;
            dynamic res = ctx.Recognize(ref status);
            if (res == null) return result;
            try
            {
                dynamic alts = res.AlternatesFromSelection(0, -1, maxAlternates);
                for (int i = 0; i < (int)alts.Count; i++) { string a = alts.Item(i).String; if (!string.IsNullOrWhiteSpace(a) && !result.Contains(a)) result.Add(a); }
            }
            catch { }
            if (result.Count == 0) { string top = res.TopString; if (!string.IsNullOrWhiteSpace(top)) result.Add(top); }
            return result;
        }
    }
}

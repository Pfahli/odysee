namespace OdySee.Convert
{
    public enum UseCase { Games, Movies }

    /// <summary>Measured quality and latency of one model + input size (Sintel ground truth, RTX 3080, DirectML; docs/11).</summary>
    public sealed class ModelProfile
    {
        public string Id; public int Height; // Height 0 = fixed-size model
        public double AbsRel, Delta, Flicker, Ms;
        public string Summary => $"error {AbsRel:0.000} · {Delta:0.0} % accurate pixels · flicker {Flicker:0.0} % · {Ms:0.0} ms per depth frame (RTX 3080)";
    }

    /// <summary>
    /// Which model to use for what, based on our Sintel measurements.
    /// Games: latency first. The depth map lags the picture by the model time, so in fast motion a slow model makes depth
    /// "trail" the image. Target ≤ ~20 ms. Movies: quality and temporal stability first; latency hardly matters because the
    /// output still runs at the display refresh rate and video motion is smoother.
    /// </summary>
    public static class ModelAdvice
    {
        public static readonly ModelProfile[] Measured =
        {
            new ModelProfile { Id = "samsung-mde-large", AbsRel = 0.302, Delta = 48.6, Flicker = 7.6, Ms = 18.5 },
            new ModelProfile { Id = "samsung-mde-small", AbsRel = 0.315, Delta = 48.8, Flicker = 7.1, Ms = 28.4 },
            new ModelProfile { Id = "samsung-mde-tiny", AbsRel = 0.563, Delta = 31.4, Flicker = 10.1, Ms = 2.5 },
            new ModelProfile { Id = "da-v2-base", Height = 294, AbsRel = 0.321, Delta = 54.0, Flicker = 7.4, Ms = 19.3 },
            new ModelProfile { Id = "da-v2-large", Height = 294, AbsRel = 0.329, Delta = 51.1, Flicker = 6.2, Ms = 44.3 },
            new ModelProfile { Id = "da-v2-small", Height = 518, AbsRel = 0.343, Delta = 49.0, Flicker = 7.1, Ms = 43.3 },
            new ModelProfile { Id = "da-v2-small", Height = 294, AbsRel = 0.352, Delta = 45.8, Flicker = 8.5, Ms = 15.6 },
            new ModelProfile { Id = "da-v2-small-int8", Height = 294, AbsRel = 0.354, Delta = 45.4, Flicker = 10.0, Ms = 20.3 },
            new ModelProfile { Id = "da-v2-small-q4f16", Height = 294, AbsRel = 0.356, Delta = 44.9, Flicker = 9.2, Ms = 15.8 },
            new ModelProfile { Id = "vda-small-stream", AbsRel = 0.503, Delta = 28.3, Flicker = 11.1, Ms = 15.6 },
        };

        /// <summary>Profile for a model at a given dynamic input height (nearest measured), or null.</summary>
        public static ModelProfile Profile(string id, int height)
        {
            var c = Measured.Where(p => p.Id == id).ToList();
            if (c.Count == 0) return null;
            return c.OrderBy(p => p.Height == 0 ? 0 : Math.Abs(p.Height - height)).First();
        }

        // preference order per use case: (model id, dynamic input height or 0)
        private static readonly (string id, int h, string why)[] GameOrder =
        {
            ("samsung-mde-large", 0, "most accurate model at ~18 ms: depth keeps up with fast game motion"),
            ("da-v2-base", 294, "best detail at ~19 ms (non-commercial licence)"),
            ("da-v2-small", 294, "fastest full-quality model (~16 ms); low delay between picture and depth"),
            ("samsung-mde-tiny", 0, "for weak GPUs: 2.5 ms, but coarse depth"),
        };
        private static readonly (string id, int h, string why)[] MovieOrder =
        {
            ("da-v2-large", 294, "least flicker (6.2 %) and fine detail; ~44 ms is fine for video"),
            ("da-v2-base", 294, "best accuracy (54 % accurate pixels) with low flicker"),
            ("samsung-mde-small", 0, "low flicker (7.1 %) and accurate"),
            ("da-v2-small", 518, "Quality setting: flicker drops from 8.5 % to 7.1 % at 518 p"),
        };

        /// <summary>The best available model for the use case: (model, input height for dynamic models, reason).</summary>
        public static (DepthModelInfo model, int height, string why) Recommend(UseCase use, IEnumerable<DepthModelInfo> models)
        {
            var avail = models.Where(m => m.Available).ToList();
            foreach (var (id, h, why) in use == UseCase.Games ? GameOrder : MovieOrder)
            {
                var m = avail.FirstOrDefault(x => x.Id == id);
                if (m != null) return (m, h, why);
            }
            var any = avail.FirstOrDefault();
            return (any, 294, "only available model");
        }

        /// <summary>Plain-language guidance for the hub (both use cases, what would be better if downloaded).</summary>
        public static string Guide(IEnumerable<DepthModelInfo> models)
        {
            var list = models.ToList();
            string Line(UseCase u)
            {
                var (m, h, why) = Recommend(u, list);
                if (m == null) return u + ": no model available.";
                string res = m.FixedWidth > 0 ? "" : $" at {h} p";
                var best = (u == UseCase.Games ? GameOrder : MovieOrder)[0];
                string better = best.id != m.Id ? $" Best choice would be {Name(best.id, list)}{(list.Any(x => x.Id == best.id && !x.Available) ? " (not installed)" : "")}." : "";
                return $"{(u == UseCase.Games ? "Games" : "Movies")}: {m.Name}{res}. {Cap(why)}.{better}";
            }
            return Line(UseCase.Games) + "\n" + Line(UseCase.Movies);
        }

        /// <summary>One short line per use case (model and resolution only); <see cref="Guide"/> has the reasons.</summary>
        public static string Short(IEnumerable<DepthModelInfo> models)
        {
            var list = models.ToList();
            string One(UseCase u) { var (m, h, _) = Recommend(u, list); return m == null ? "—" : m.Name.Replace(" (open)", "").Replace(" (Odyssey 3D Player)", "") + (m.FixedWidth > 0 ? "" : $" · {h} p"); }
            return "Games:  " + One(UseCase.Games) + Environment.NewLine + "Movies:  " + One(UseCase.Movies);
        }

        private static string Name(string id, List<DepthModelInfo> l) => l.FirstOrDefault(x => x.Id == id)?.Name ?? id;
        private static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}

using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace OdySee.Convert
{
    /// <summary>A model that can be fetched from its public Hugging Face (git LFS) repository.</summary>
    public sealed class DownloadableModel
    {
        public string Id, Name, Repo, License, Note;
        public bool NonCommercial;
        /// <summary>(file path inside the repo, local path relative to the model folder, size in bytes)</summary>
        public (string remote, string local, long size)[] Files;
        public long TotalBytes => Files.Sum(f => f.size);
        public override string ToString() => $"{Name} · {TotalBytes / 1e6:0} MB · {License}";
    }

    /// <summary>
    /// Downloads depth models into %LOCALAPPDATA%\OdySee\models from their public repositories, verifying each file's
    /// SHA-256 against the repository's LFS metadata. Models with a non-commercial licence are never bundled; the user
    /// downloads them here after accepting the licence.
    /// </summary>
    public static class ModelDownloader
    {
        public static readonly DownloadableModel[] Catalog =
        {
            new DownloadableModel { Id = "da-v2-small", Name = "Depth Anything V2 Small (fp16)", Repo = "onnx-community/depth-anything-v2-small", License = "Apache-2.0",
                Files = new[] { ("onnx/model_fp16.onnx", "depth_anything_v2_small.fp16.onnx", 49642442L) } },
            new DownloadableModel { Id = "da-v2-small-int8", Name = "Depth Anything V2 Small (int8)", Repo = "onnx-community/depth-anything-v2-small", License = "Apache-2.0",
                Files = new[] { ("onnx/model_int8.onnx", "depth_anything_v2_small.int8.onnx", 27258801L) } },
            new DownloadableModel { Id = "da-v2-small-q4f16", Name = "Depth Anything V2 Small (q4f16)", Repo = "onnx-community/depth-anything-v2-small", License = "Apache-2.0",
                Files = new[] { ("onnx/model_q4f16.onnx", "depth_anything_v2_small.q4f16.onnx", 19126267L) } },
            new DownloadableModel { Id = "vda-small-stream", Name = "Video Depth Anything Small (streaming)", Repo = "EmreGneri/video-depth-anything-small-stream", License = "Apache-2.0",
                Note = "community ONNX export of the official Apache-2.0 weights, 154×266",
                Files = new[] { ("encoder_fp16.onnx", "vda-small-stream/encoder_fp16.onnx", 43327081L), ("bootstrap_fp16.onnx", "vda-small-stream/bootstrap_fp16.onnx", 14170095L), ("stream_fp16.onnx", "vda-small-stream/stream_fp16.onnx", 15536625L) } },
            new DownloadableModel { Id = "da-v2-base", Name = "Depth Anything V2 Base (fp16)", Repo = "onnx-community/depth-anything-v2-base", License = "CC-BY-NC-4.0", NonCommercial = true,
                Note = "better detail, ~4× slower than Small; personal / non-commercial use only",
                Files = new[] { ("onnx/model_fp16.onnx", "depth_anything_v2_base.fp16.onnx", 194600000L) } },
            new DownloadableModel { Id = "da-v2-large", Name = "Depth Anything V2 Large (fp16)", Repo = "onnx-community/depth-anything-v2-large", License = "CC-BY-NC-4.0", NonCommercial = true,
                Note = "best detail, ~13× slower than Small; personal / non-commercial use only",
                Files = new[] { ("onnx/model_fp16.onnx", "depth_anything_v2_large.fp16.onnx", 668700000L) } },
        };

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromHours(2) };
        static ModelDownloader() { Http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Hub/0.4"); }

        public static bool IsInstalled(DownloadableModel m) =>
            m.Files.All(f => File.Exists(Path.Combine(DepthModelCatalog.UserModelDir, f.local)) || File.Exists(Path.Combine(AppContext.BaseDirectory, "models", f.local)));

        /// <summary>Downloads all files of a model. progress: (bytes done, bytes total). Throws on hash mismatch.</summary>
        public static async Task DownloadAsync(DownloadableModel m, IProgress<(long done, long total)> progress, CancellationToken ct)
        {
            var hashes = await LfsHashesAsync(m.Repo, ct);
            long done = 0, total = m.TotalBytes;
            foreach (var (remote, local, _) in m.Files)
            {
                string dst = Path.Combine(DepthModelCatalog.UserModelDir, local);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                string tmp = dst + ".part";
                string url = $"https://huggingface.co/{m.Repo}/resolve/main/{remote}";
                using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    using var sha = SHA256.Create();
                    using (var src = await resp.Content.ReadAsStreamAsync(ct))
                    using (var fs = File.Create(tmp))
                    {
                        var buf = new byte[1 << 20]; int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                        {
                            await fs.WriteAsync(buf, 0, n, ct);
                            sha.TransformBlock(buf, 0, n, null, 0);
                            done += n; progress?.Report((done, total));
                        }
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    string got = System.Convert.ToHexString(sha.Hash).ToLowerInvariant();
                    if (hashes.TryGetValue(remote, out var want) && want != got)
                    {
                        File.Delete(tmp);
                        throw new InvalidDataException($"{remote}: SHA-256 mismatch (expected {want}, got {got})");
                    }
                }
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
            }
        }

        /// <summary>SHA-256 of every LFS file in the repository (Hugging Face API, blobs=true).</summary>
        private static async Task<Dictionary<string, string>> LfsHashesAsync(string repo, CancellationToken ct)
        {
            var map = new Dictionary<string, string>();
            try
            {
                var json = await Http.GetStringAsync($"https://huggingface.co/api/models/{repo}?blobs=true", ct);
                using var doc = JsonDocument.Parse(json);
                foreach (var s in doc.RootElement.GetProperty("siblings").EnumerateArray())
                    if (s.TryGetProperty("lfs", out var lfs) && lfs.TryGetProperty("sha256", out var h))
                        map[s.GetProperty("rfilename").GetString()] = h.GetString();
            }
            catch (HttpRequestException) { } // offline API: download still works, just without the hash check
            return map;
        }
    }
}

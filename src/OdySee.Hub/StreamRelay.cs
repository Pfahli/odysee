using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace OdySee.HubApp
{
    /// <summary>
    /// Local relay for web video streams that are only served to requests with the site's headers (browser User-Agent,
    /// Referer, Origin) which the Media Engine cannot send. It listens on 127.0.0.1 only, forwards GET/HEAD with byte ranges
    /// and adds the headers yt-dlp reported for that stream. Nothing is stored; each registered stream gets a random path.
    /// </summary>
    internal static class StreamRelay
    {
        private static TcpListener _listener;
        private static int _port;
        private static readonly ConcurrentDictionary<string, (string url, Dictionary<string, string> headers)> _streams = new();
        private static readonly HttpClient _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.None })
        { Timeout = Timeout.InfiniteTimeSpan };
        private static readonly object _lock = new();

        /// <summary>Returns a local address (http://127.0.0.1:port/…) that plays <paramref name="url"/> with <paramref name="headers"/>.</summary>
        public static string Register(string url, Dictionary<string, string> headers, string ext = "mp4")
        {
            lock (_lock)
            {
                if (_listener == null)
                {
                    _listener = new TcpListener(IPAddress.Loopback, 0);
                    _listener.Start();
                    _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                    _ = Task.Run(AcceptLoop);
                }
            }
            string id = Guid.NewGuid().ToString("N");
            _streams[id] = (url, headers ?? new Dictionary<string, string>());
            return $"http://127.0.0.1:{_port}/{id}.{ext}";
        }

        private static async Task AcceptLoop()
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => Handle(c));
            }
        }

        private static async Task Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var net = client.GetStream();
                    // request head (up to the blank line)
                    var head = new StringBuilder(); var buf = new byte[1];
                    while (head.Length < 16384 && !head.ToString().EndsWith("\r\n\r\n"))
                    {
                        if (await net.ReadAsync(buf) == 0) return;
                        head.Append((char)buf[0]);
                    }
                    var lines = head.ToString().Split("\r\n");
                    var first = lines[0].Split(' ');
                    if (first.Length < 2) return;
                    string method = first[0].ToUpperInvariant(), path = first[1].TrimStart('/');
                    string id = path.Split('.', '?')[0];
                    if (!_streams.TryGetValue(id, out var s)) { await Write(net, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
                    string range = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim()).FirstOrDefault();

                    using var req = new HttpRequestMessage(method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, s.url);
                    foreach (var (k, v) in s.headers)
                        if (!req.Headers.TryAddWithoutValidation(k, v)) req.Content?.Headers.TryAddWithoutValidation(k, v);
                    if (range != null) req.Headers.TryAddWithoutValidation("Range", range);
                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                    var sb = new StringBuilder();
                    sb.Append($"HTTP/1.1 {(int)resp.StatusCode} {resp.ReasonPhrase}\r\n");
                    var ch = resp.Content.Headers;
                    if (ch.ContentType != null) sb.Append("Content-Type: ").Append(ch.ContentType).Append("\r\n");
                    if (ch.ContentLength != null) sb.Append("Content-Length: ").Append(ch.ContentLength).Append("\r\n");
                    if (ch.ContentRange != null) sb.Append("Content-Range: ").Append(ch.ContentRange).Append("\r\n");
                    sb.Append("Accept-Ranges: bytes\r\nConnection: close\r\n\r\n");
                    await Write(net, sb.ToString());
                    if (method != "HEAD")
                    {
                        await using var body = await resp.Content.ReadAsStreamAsync();
                        await body.CopyToAsync(net);   // ends when the player closes the connection (seeking): fine
                    }
                }
                catch (IOException) { }
                catch (HttpRequestException) { }
                catch (ObjectDisposedException) { }
            }
        }

        private static Task Write(Stream s, string text) { var b = Encoding.ASCII.GetBytes(text); return s.WriteAsync(b, 0, b.Length); }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Corra.Tests
{
    /// <summary>A request the mock handler saw (body read before the SDK disposes it).</summary>
    public sealed class SeenRequest
    {
        public string Method { get; set; } = "";
        public Uri Uri { get; set; } = null!;
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; set; } = Array.Empty<byte>();
        public string BodyText => Encoding.UTF8.GetString(Body);
        public string Path => Uri.AbsolutePath;
    }

    /// <summary>An HttpMessageHandler that answers from a function and records every request.</summary>
    public sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<SeenRequest, HttpResponseMessage> _answer;
        public ConcurrentQueue<SeenRequest> Requests { get; } = new();

        public MockHttpHandler(Func<SeenRequest, HttpResponseMessage> answer) { _answer = answer; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var seen = new SeenRequest { Method = request.Method.Method, Uri = request.RequestUri! };
            foreach (var h in request.Headers) seen.Headers[h.Key] = string.Join(",", h.Value);
            if (request.Content != null)
            {
                foreach (var h in request.Content.Headers) seen.Headers[h.Key] = string.Join(",", h.Value);
                seen.Body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }
            Requests.Enqueue(seen);
            return _answer(seen);
        }

        public static HttpResponseMessage Json(int status, object body, string? requestId = "req-1", Action<HttpResponseMessage>? extra = null)
        {
            var r = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body is string s ? s : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            if (requestId != null) r.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
            extra?.Invoke(r);
            return r;
        }

        public static HttpResponseMessage Error(int status, string code, string message = "refused", object? details = null, string requestId = "req-err",
            int? retryAfter = null)
        {
            return Json(status, new { error = new { code, message, details = details ?? new { }, correlation_id = requestId } }, requestId, r =>
            {
                if (retryAfter.HasValue) r.Headers.TryAddWithoutValidation("Retry-After", retryAfter.Value.ToString());
            });
        }
    }

    /// <summary>
    /// An in-memory Corra: the Corra account token endpoint, the Data Warehouse public API (uploads here; sources,
    /// pipelines and marts in <see cref="InMemoryProducts"/>), Corra Intelligence and Corra DBaaS, with knobs to inject
    /// failures. Answers like the 2026-12-16 contracts.
    /// </summary>
    public sealed class FakeCorra
    {
        public const string KeyId = "CAKQ2D7N4V6X2Z3B5C7H";
        public const string Secret = "s3cr3t-Example-Secret-Key_0123456789abcd"; // 40 chars, test only

        public MockHttpHandler Handler { get; }
        public int TokensIssued;
        public string? LastTokenRequestBody;
        public string? LastBasic;
        public int TokenLifetimeSeconds { get; set; } = 900;
        public long PartSize { get; set; } = 8L * 1024 * 1024;
        public Func<SeenRequest, HttpResponseMessage?>? Intercept { get; set; }
        public readonly ConcurrentDictionary<string, UploadRecord> Uploads = new();
        public readonly HashSet<string> Folders = new() { "loans-daily" };
        public int Polls;
        public Func<int, string> LoadStatusForPoll { get; set; } = _ => "loaded";

        /// <summary>Corra Intelligence, Corra DBaaS and the rest of Corra Data Warehouse, in memory.</summary>
        public InMemoryProducts Products { get; } = new();
        private int _ids;

        public sealed class UploadRecord
        {
            public string Id = "";
            public string Folder = "";
            public string FileName = "";
            public long Size;
            public string? Sha256;
            public string Status = "uploading";
            public ConcurrentDictionary<int, byte[]> Parts = new();
            public int PartsTotal;
        }

        public FakeCorra()
        {
            Handler = new MockHttpHandler(Answer);
        }

        public IEnumerable<SeenRequest> Seen(string pathContains, string? method = null) =>
            Handler.Requests.Where(r => r.Path.Contains(pathContains) && (method == null || r.Method == method));

        /// <summary>CreateUpload calls (POST …/dw/v1/uploads).</summary>
        public List<SeenRequest> Creates() => Seen("/dw/v1/uploads", "POST").Where(r => r.Path.EndsWith("/dw/v1/uploads")).ToList();

        private HttpResponseMessage Answer(SeenRequest req)
        {
            if (req.Path.EndsWith("/oauth2/token"))
            {
                req.Headers.TryGetValue("Authorization", out var auth);
                LastBasic = auth;
                LastTokenRequestBody = req.BodyText;
                var intercepted = Intercept?.Invoke(req);
                if (intercepted != null) return intercepted;
                var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.EscapeDataString(KeyId) + ":" + Uri.EscapeDataString(Secret)));
                if (auth != expected) return MockHttpHandler.Json(401, new { error = "invalid_client", error_description = "Client authentication failed." });
                var n = Interlocked.Increment(ref TokensIssued);
                return MockHttpHandler.Json(200, new { access_token = $"eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ0b2tlbi{n}In0.c2lnbmF0dXJl{n}", token_type = "Bearer", expires_in = TokenLifetimeSeconds, scope = "" });
            }

            var hit = Intercept?.Invoke(req);
            if (hit != null) return hit;
            if (!req.Headers.TryGetValue("Authorization", out var bearer) || !bearer.StartsWith("Bearer eyJ"))
            {
                return MockHttpHandler.Error(401, "TOKEN_INVALID");
            }

            var path = req.Path.Replace("/api/public", "");
            if (path == "/dw/v1/caller-identity")
            {
                return MockHttpHandler.Json(200, new { access_key_id = KeyId, organisation_id = "org_1", environment = "production", workspace_id = "ws_1", folders = Folders.ToArray(), permissions = new[] { "console.files.upload" } });
            }
            if (path == "/dw/v1/uploads" && req.Method == "POST")
            {
                var body = JsonDocument.Parse(req.Body).RootElement;
                var folder = body.GetProperty("folder").GetString()!;
                if (!Folders.Contains(folder)) return MockHttpHandler.Error(403, "FOLDER_NOT_PERMITTED", "The folder is not one of this key's.", new { folder });
                var size = body.GetProperty("size_bytes").GetInt64();
                var rec = new UploadRecord
                {
                    Id = "upl_" + Interlocked.Increment(ref _ids).ToString("D6"),
                    Folder = folder,
                    FileName = body.GetProperty("file_name").GetString()!,
                    Size = size,
                    Sha256 = body.TryGetProperty("sha256", out var sh) ? sh.GetString() : null,
                    PartsTotal = (int)((size + PartSize - 1) / PartSize),
                };
                Uploads[rec.Id] = rec;
                return MockHttpHandler.Json(201, View(rec));
            }
            if (path == "/dw/v1/drop-folders")
            {
                return MockHttpHandler.Json(200, new { items = Folders.Select(f => new { name = f, source_id = "src_" + f, source_name = f }).ToArray(), next_token = (string?)null });
            }
            if (path == "/dw/v1/uploads" && req.Method == "GET")
            {
                return MockHttpHandler.Json(200, new { items = Uploads.Values.Select(View).ToArray(), next_token = (string?)null });
            }
            if (path.StartsWith("/dw/v1/uploads/"))
            {
                var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // dw v1 uploads {id} [parts n | complete | abort]
                if (!Uploads.TryGetValue(segs[3], out var rec)) return MockHttpHandler.Error(404, "NOT_FOUND");
                if (segs.Length == 4 && req.Method == "GET")
                {
                    Interlocked.Increment(ref Polls);
                    return MockHttpHandler.Json(200, View(rec));
                }
                if (segs.Length == 6 && segs[4] == "parts" && req.Method == "PUT")
                {
                    var n = int.Parse(segs[5]);
                    var sha = Hex(SHA256.HashData(req.Body));
                    if (!string.Equals(req.Headers.GetValueOrDefault("x-corra-content-sha256"), sha, StringComparison.OrdinalIgnoreCase))
                    {
                        return MockHttpHandler.Error(422, "CHECKSUM_MISMATCH", "The part changed on the way.", new { part_number = n });
                    }
                    var expected = Math.Min(PartSize, rec.Size - (n - 1) * PartSize);
                    if (req.Body.Length != expected) return MockHttpHandler.Error(422, "VALIDATION_FAILED", "Wrong part size.");
                    rec.Parts[n] = req.Body;
                    return MockHttpHandler.Json(200, new { upload_id = rec.Id, part_number = n, size_bytes = req.Body.Length, sha256 = sha, parts_received = rec.Parts.Count });
                }
                if (segs.Length == 5 && segs[4] == "complete")
                {
                    if (rec.Status == "uploaded") return MockHttpHandler.Json(200, View(rec));
                    var missing = Enumerable.Range(1, rec.PartsTotal).Where(p => !rec.Parts.ContainsKey(p)).ToArray();
                    if (missing.Length > 0) return MockHttpHandler.Error(409, "UPLOAD_INCOMPLETE", "Parts are missing.", new { missing_parts = missing });
                    var whole = Enumerable.Range(1, rec.PartsTotal).SelectMany(p => rec.Parts[p]).ToArray();
                    if (rec.Sha256 != null && !string.Equals(Hex(SHA256.HashData(whole)), rec.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return MockHttpHandler.Error(422, "VALIDATION_FAILED", "The file's SHA-256 does not match.");
                    }
                    rec.Status = "uploaded";
                    return MockHttpHandler.Json(200, View(rec));
                }
                if (segs.Length == 5 && segs[4] == "abort")
                {
                    rec.Status = "aborted";
                    rec.Parts.Clear();
                    return MockHttpHandler.Json(200, View(rec));
                }
            }
            var product = Products.Answer(req, path);
            if (product != null) return product;
            return MockHttpHandler.Error(404, "NOT_FOUND", "no route " + req.Method + " " + req.Path);
        }

        public object View(UploadRecord r) => new
        {
            upload_id = r.Id,
            folder = r.Folder,
            file_name = r.FileName,
            status = r.Status,
            size_bytes = r.Size,
            part_size_bytes = PartSize,
            parts_total = r.PartsTotal,
            parts_received = r.Parts.Count,
            file_sha256 = r.Sha256,
            created_at = "2026-12-16T10:00:00Z",
            expires_at = "2026-12-17T10:00:00Z",
            completed_at = r.Status == "uploaded" ? "2026-12-16T10:01:00Z" : null,
            load = new { status = r.Status == "uploaded" ? LoadStatusForPoll(Polls) : "none", rows_loaded = r.Status == "uploaded" ? 1200 : (int?)null },
        };

        public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
    }

    /// <summary>Collects every log line.</summary>
    public sealed class ListLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new L(this, categoryName);

        public void Dispose() { }

        private sealed class L : ILogger
        {
            private readonly ListLoggerProvider _p;
            private readonly string _c;
            public L(ListLoggerProvider p, string c) { _p = p; _c = c; }
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                _p.Lines.Enqueue($"{logLevel} {_c}: {formatter(state, exception)} {exception}");
        }
    }

    /// <summary>Resets process-wide SDK state around a test and makes retries instant.</summary>
    public abstract class SdkTestBase : IDisposable
    {
        protected readonly List<TimeSpan> Delays = new();
        private readonly Dictionary<string, string?> _env = new();
        protected readonly string TempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "corra-sdk-tests-" + Guid.NewGuid().ToString("N"));

        protected SdkTestBase()
        {
            System.IO.Directory.CreateDirectory(TempDir);
            TokenProvider.ClearCache();
            TokenProvider.Clock = () => DateTimeOffset.UtcNow;
            RetryPolicy.Delay = (d, ct) => { lock (Delays) Delays.Add(d); return Task.CompletedTask; };
            RetryPolicy.Random01 = () => 0.5;
            foreach (var v in new[] { "CORRA_ACCESS_KEY_ID", "CORRA_SECRET_ACCESS_KEY", "CORRA_PROFILE", "CORRA_REGION", "CORRA_SHARED_CREDENTIALS_FILE",
                         "CORRA_CONFIG_FILE", "CORRA_ENDPOINT_URL_DATAWAREHOUSE", "CORRA_ENDPOINT_URL_INTELLIGENCE", "CORRA_ENDPOINT_URL_DBAAS",
                         "CORRA_ENDPOINT_URL_ACCOUNT", "CORRA_ENDPOINT_URL", "CORRA_MAX_ATTEMPTS", "CORRA_RETRY_MODE",
                         "CORRA_READ_TIMEOUT", "CORRA_CONNECT_TIMEOUT", "CORRA_CA_BUNDLE", "CORRA_ORGANISATION_ID",
                         "CORRA_ENABLE_PLANNED_OPERATIONS", "HTTPS_PROXY", "https_proxy", "NO_PROXY", "no_proxy",
                         "CORRA_HOME", "CORRA_UPLOAD_STATE_DIR", "CORRA_MCP_WAREHOUSE_URL", "CORRA_MCP_WAREHOUSE_CLIENT_ID",
                         "CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE", "CORRA_MCP_WAREHOUSE_SIGNING_ALGORITHM", "CORRA_MCP_WAREHOUSE_SCOPE",
                         "CORRA_MCP_WAREHOUSE_CLIENT_CERT_FILE", "CORRA_MCP_WAREHOUSE_CLIENT_CERT_KEY_FILE", "CORRA_MCP_CAPABILITIES_URL" })
            {
                _env[v] = Environment.GetEnvironmentVariable(v);
                Environment.SetEnvironmentVariable(v, null);
            }
            Environment.SetEnvironmentVariable("CORRA_HOME", TempDir);
        }

        public void Dispose()
        {
            foreach (var kv in _env) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            RetryPolicy.Delay = (d, ct) => Task.Delay(d, ct);
            RetryPolicy.Random01 = () => ThreadSafeRandom.NextDouble();
            TokenProvider.Clock = () => DateTimeOffset.UtcNow;
            TokenProvider.ClearCache();
            try { System.IO.Directory.Delete(TempDir, true); } catch (System.IO.IOException) { }
        }

        protected static T Config<T>(FakeCorra fake, ILoggerFactory? logs = null) where T : ClientConfig, new() =>
            new T { Region = "ng", HttpMessageHandler = fake.Handler, LoggerFactory = logs };

        protected static BasicCorraCredentials Creds => new(FakeCorra.KeyId, FakeCorra.Secret);
    }
}

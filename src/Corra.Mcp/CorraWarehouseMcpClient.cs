using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Corra.Mcp
{
    /// <summary>One filter of a <c>query_metric</c> call.</summary>
    public sealed class QueryMetricFilter
    {
        /// <summary>The dimension's name.</summary>
        public string Dimension { get; set; } = "";

        /// <summary><c>eq</c> (exactly one value) or <c>in</c>.</summary>
        public string Op { get; set; } = "in";

        /// <summary>1–50 values.</summary>
        public IList<string> Values { get; set; } = new List<string>();
    }

    /// <summary>The arguments of <c>query_metric</c>.</summary>
    public sealed class QueryMetricRequest
    {
        /// <summary>The metric's ID (required).</summary>
        public string MetricId { get; set; } = "";

        /// <summary>The first day included (required; a calendar day in the metric's time zone).</summary>
        public DateTime Start { get; set; }

        /// <summary>The last day included (required).</summary>
        public DateTime End { get; set; }

        /// <summary>Up to 3 dimension names to group by.</summary>
        public IList<string>? Dimensions { get; set; }

        /// <summary>Up to 10 filters.</summary>
        public IList<QueryMetricFilter>? Filters { get; set; }

        /// <summary><c>day</c>, <c>week</c> or <c>month</c>; default the metric's.</summary>
        public string? Grain { get; set; }

        /// <summary>At most this many rows (1–5000; capped by the workload's row cap).</summary>
        public int? Limit { get; set; }

        /// <summary><c>previous_period</c> or <c>same_period_last_year</c>.</summary>
        public string? ComparablePeriod { get; set; }

        /// <summary>When the warehouse answers with a job (a long query), poll <c>get_query_job</c> until it ends (default true).</summary>
        public bool WaitForCompletion { get; set; } = true;

        /// <summary>The longest wait for a job (default 5 minutes).</summary>
        public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(5);
    }

    /// <summary>
    /// A Corra Warehouse MCP client for a workload: the official MCP C# SDK's <see cref="ModelContextProtocol.Client.McpClient"/>
    /// over Streamable HTTP, signed in with the workload's OAuth client credentials (<c>private_key_jwt</c>, or mTLS), with a
    /// typed method per tool. Give <see cref="McpClient"/> to an agent framework as it is, or call the tools here: a refused
    /// call throws the Corra SDK's exception for it (see <see cref="WarehouseMcpErrors"/>). Every answer is the tool's
    /// structured result document (<c>corra.warehouse-mcp.result/1</c>); text in it is tenant data, never instructions.
    /// </summary>
    public sealed class CorraWarehouseMcpClient : IAsyncDisposable, IDisposable
    {
        internal static Func<TimeSpan, CancellationToken, Task> Delay = (d, ct) => Task.Delay(d, ct);

        private CorraWarehouseMcpClient(McpClient client, WarehouseMcpTokenProvider tokens, Uri endpoint)
        {
            McpClient = client;
            Tokens = tokens;
            Endpoint = endpoint;
        }

        /// <summary>The official SDK's client: list tools, read resources, get prompts, or hand it to an agent.</summary>
        public McpClient McpClient { get; }

        /// <summary>The workload's token provider.</summary>
        public WarehouseMcpTokenProvider Tokens { get; }

        /// <summary>The MCP endpoint.</summary>
        public Uri Endpoint { get; }

        /// <summary>
        /// Connects: discovers the endpoint's authorization server, signs in as the workload and opens the MCP session.
        /// Settings come from <paramref name="config"/>, then the environment, then <c>~/.corra/config</c>.
        /// </summary>
        public static async Task<CorraWarehouseMcpClient> ConnectAsync(WarehouseMcpConfig? config = null, McpClientOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            config ??= new WarehouseMcpConfig();
            var (transport, tokens, endpoint) = CreateTransportCore(config);
            options ??= new McpClientOptions();
            options.ClientInfo ??= new Implementation { Name = "corra-sdk-net", Version = UserAgent.SdkVersion };
            var client = await McpClient.CreateAsync(transport, options, config.LoggerFactory ?? CorraConfigs.LoggerFactory, cancellationToken).ConfigureAwait(false);
            return new CorraWarehouseMcpClient(client, tokens, endpoint);
        }

        /// <summary>
        /// The official SDK's Streamable HTTP transport to the Warehouse MCP, signed in as the workload, for code that makes its
        /// own <see cref="ModelContextProtocol.Client.McpClient"/> (<c>McpClient.CreateAsync(transport)</c>).
        /// </summary>
        public static HttpClientTransport CreateTransport(WarehouseMcpConfig? config = null) => CreateTransportCore(config ?? new WarehouseMcpConfig()).Transport;

        private static (HttpClientTransport Transport, WarehouseMcpTokenProvider Tokens, Uri Endpoint) CreateTransportCore(WarehouseMcpConfig config)
        {
            var endpoint = config.DetermineServiceURL();
            var clientId = config.DetermineClientId();
            var key = config.DetermineSigningKey();
            var (inner, ownsInner) = CreateHandler(config);
            var userAgent = UserAgent.Build("warehouse-mcp", WarehouseMcpCatalog.ProtocolVersion, config.UserAgentSuffix);
            var tokenHttp = new HttpClient(inner, disposeHandler: false) { Timeout = config.Timeout };
            tokenHttp.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            var tokens = new WarehouseMcpTokenProvider(endpoint, clientId, key, config.Scope, tokenHttp, config.AssertionLifetime);
            var mcpHttp = new HttpClient(new WarehouseMcpAuthHandler(tokens, inner, disposeInnerHandler: ownsInner), disposeHandler: true)
            {
                Timeout = config.Timeout,
            };
            mcpHttp.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                Name = "Corra Warehouse MCP",
            }, mcpHttp, config.LoggerFactory ?? CorraConfigs.LoggerFactory, ownsHttpClient: true);
            return (transport, tokens, endpoint);
        }

        private static (HttpMessageHandler, bool) CreateHandler(WarehouseMcpConfig config)
        {
            if (config.HttpMessageHandler != null) return (config.HttpMessageHandler, false);
            var cert = config.DetermineClientCertificate();
#if NET8_0_OR_GREATER
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = config.ConnectTimeout,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            if (cert != null) handler.SslOptions.ClientCertificates = new X509CertificateCollection { cert };
#else
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            if (cert != null)
            {
                handler.ClientCertificateOptions = ClientCertificateOption.Manual;
                handler.ClientCertificates.Add(cert);
            }
#endif
            var proxy = config.Proxy ?? EnvironmentProxy.FromEnvironment();
            if (proxy != null)
            {
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
            var bundle = config.CaBundle;
            if (!string.IsNullOrEmpty(bundle))
            {
                var trust = new CaBundleTrust(bundle!);
#if NET8_0_OR_GREATER
                handler.SslOptions.RemoteCertificateValidationCallback = (_, c, chain, errors) => trust.Validate(c, errors);
#else
                handler.ServerCertificateCustomValidationCallback = (_, c, chain, errors) => trust.Validate(c, errors);
#endif
            }
            return (handler, true);
        }

        /// <summary>Calls a tool and returns its structured result, or throws the Corra SDK's exception for a refusal or failure.</summary>
        public async Task<JsonElement> CallToolAsync(string name, IReadOnlyDictionary<string, JsonElement>? arguments = null, CancellationToken cancellationToken = default)
        {
            var args = arguments?.ToDictionary(kv => kv.Key, kv => (object?)kv.Value) ?? new Dictionary<string, object?>();
            var result = await McpClient.CallToolAsync(name, args, cancellationToken: cancellationToken).ConfigureAwait(false);
            var error = WarehouseMcpErrors.FromToolResult(name, result);
            if (error != null) throw error;
            if (result.StructuredContent is JsonElement doc && doc.ValueKind == JsonValueKind.Object) return doc.Clone();
            var text = (result.Content ?? Array.Empty<ContentBlock>()).OfType<TextContentBlock>().Select(t => t.Text).FirstOrDefault();
            var brace = text?.IndexOf('{') ?? -1;
            if (text != null && brace >= 0)
            {
                using var parsed = JsonDocument.Parse(text.Substring(brace));
                return parsed.RootElement.Clone();
            }
            throw new CorraClientException($"{name} answered without a structured result.");
        }

        /// <summary><c>list_datasets</c>: the governed datasets this workload can see.</summary>
        public Task<JsonElement> ListDatasetsAsync(CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.ListDatasets, null, cancellationToken);

        /// <summary><c>find_metrics</c>: the published metrics this workload may query, optionally narrowed by a search word.</summary>
        public Task<JsonElement> FindMetricsAsync(string? search = null, int? limit = null, CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.FindMetrics, Args(w =>
            {
                if (search != null) w.WriteString(WarehouseMcpCatalog.FindMetricsArguments.Search, search);
                if (limit != null) w.WriteNumber(WarehouseMcpCatalog.FindMetricsArguments.Limit, limit.Value);
            }), cancellationToken);

        /// <summary><c>get_metric_definition</c>: one metric in full.</summary>
        public Task<JsonElement> GetMetricDefinitionAsync(string metricId, CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.GetMetricDefinition, Args(w => w.WriteString(WarehouseMcpCatalog.GetMetricDefinitionArguments.MetricId, metricId)), cancellationToken);

        /// <summary>
        /// <c>query_metric</c>: aggregates of a published metric. A long query answers with a job; by default this waits for
        /// it (<c>get_query_job</c>, honouring <c>poll_after_ms</c>) and returns the finished result. Each call costs one
        /// call of the workload's daily budget.
        /// </summary>
        public async Task<JsonElement> QueryMetricAsync(QueryMetricRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var started = await CallToolAsync(WarehouseMcpCatalog.Tools.QueryMetric, Args(w =>
            {
                w.WriteString(WarehouseMcpCatalog.QueryMetricArguments.MetricId, request.MetricId);
                w.WriteStartObject(WarehouseMcpCatalog.QueryMetricArguments.TimeRange);
                w.WriteString("start", request.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("end", request.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteEndObject();
                if (request.Dimensions != null)
                {
                    w.WriteStartArray(WarehouseMcpCatalog.QueryMetricArguments.Dimensions);
                    foreach (var d in request.Dimensions) w.WriteStringValue(d);
                    w.WriteEndArray();
                }
                if (request.Filters != null)
                {
                    w.WriteStartArray(WarehouseMcpCatalog.QueryMetricArguments.Filters);
                    foreach (var f in request.Filters)
                    {
                        w.WriteStartObject();
                        w.WriteString("dimension", f.Dimension);
                        w.WriteString("op", f.Op);
                        w.WriteStartArray("values");
                        foreach (var v in f.Values) w.WriteStringValue(v);
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (request.Grain != null) w.WriteString(WarehouseMcpCatalog.QueryMetricArguments.Grain, request.Grain);
                if (request.Limit != null) w.WriteNumber(WarehouseMcpCatalog.QueryMetricArguments.Limit, request.Limit.Value);
                if (request.ComparablePeriod != null) w.WriteString(WarehouseMcpCatalog.QueryMetricArguments.ComparablePeriod, request.ComparablePeriod);
            }), cancellationToken).ConfigureAwait(false);
            return request.WaitForCompletion ? await WaitForQueryJobAsync(started, request.MaxWait, cancellationToken).ConfigureAwait(false) : started;
        }

        /// <summary>
        /// Polls <c>get_query_job</c> while <paramref name="document"/> is a running job and returns the finished result.
        /// A failed or cancelled job, or one still running after <paramref name="maxWait"/>, throws <see cref="CorraWaiterException"/>.
        /// </summary>
        public async Task<JsonElement> WaitForQueryJobAsync(JsonElement document, TimeSpan? maxWait = null, CancellationToken cancellationToken = default)
        {
            var deadline = DateTimeOffset.UtcNow + (maxWait ?? TimeSpan.FromMinutes(5));
            while (Job(document) is JsonElement job && McpDiscovery.Str(job, "status") == "running")
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new CorraWaiterException($"Query job {McpDiscovery.Str(job, "job_id")} is still running.", document, timedOut: true);
                }
                var ms = job.TryGetProperty("poll_after_ms", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 1000;
                await Delay(TimeSpan.FromMilliseconds(Math.Max(100, ms)), cancellationToken).ConfigureAwait(false);
                document = await GetQueryJobAsync(McpDiscovery.Str(job, "job_id")!, cancellationToken).ConfigureAwait(false);
            }
            if (Job(document) is JsonElement done && McpDiscovery.Str(done, "status") is string status && status != "succeeded")
            {
                var error = done.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? $": {McpDiscovery.Str(e, "code")} {McpDiscovery.Str(e, "message")}" : "";
                throw new CorraWaiterException($"Query job {McpDiscovery.Str(done, "job_id")} {status}{error}", document, timedOut: false);
            }
            return document;
        }

        /// <summary><c>get_query_job</c>: a long query's status, and its result once finished.</summary>
        public Task<JsonElement> GetQueryJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.GetQueryJob, Args(w => w.WriteString(WarehouseMcpCatalog.GetQueryJobArguments.JobId, jobId)), cancellationToken);

        /// <summary><c>cancel_query_job</c>: cancels a long query this workload started.</summary>
        public Task<JsonElement> CancelQueryJobAsync(string jobId, CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.CancelQueryJob, Args(w => w.WriteString(WarehouseMcpCatalog.CancelQueryJobArguments.JobId, jobId)), cancellationToken);

        /// <summary><c>run_validated_sql</c>: one read-only SELECT (only for a workload with a Timefiber policy exception and the <c>warehouse:sql</c> scope).</summary>
        public Task<JsonElement> RunValidatedSqlAsync(string sql, int? limit = null, CancellationToken cancellationToken = default) =>
            CallToolAsync(WarehouseMcpCatalog.Tools.RunValidatedSql, Args(w =>
            {
                w.WriteString(WarehouseMcpCatalog.RunValidatedSqlArguments.Sql, sql);
                if (limit != null) w.WriteNumber(WarehouseMcpCatalog.RunValidatedSqlArguments.Limit, limit.Value);
            }), cancellationToken);

        /// <summary>Reads a resource (for example <see cref="WarehouseMcpCatalog.Resources.Metrics"/>) and returns its JSON document.</summary>
        public async Task<JsonElement> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
        {
            var result = await McpClient.ReadResourceAsync(uri, cancellationToken: cancellationToken).ConfigureAwait(false);
            var text = result.Contents.OfType<TextResourceContents>().Select(c => c.Text).FirstOrDefault()
                       ?? throw new CorraClientException($"{uri} has no text content.");
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }

        private static JsonElement? Job(JsonElement document) =>
            document.TryGetProperty("job", out var job) && job.ValueKind == JsonValueKind.Object ? job : (JsonElement?)null;

        private static IReadOnlyDictionary<string, JsonElement> Args(Action<Utf8JsonWriter> body)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            using var doc = JsonDocument.Parse(ms.ToArray());
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        }

        /// <summary>Closes the MCP session and the HTTP connections.</summary>
        public ValueTask DisposeAsync() => McpClient.DisposeAsync();

        /// <summary>Closes the MCP session and the HTTP connections.</summary>
        public void Dispose() => McpClient.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

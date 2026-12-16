using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Corra.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Corra
{
    /// <summary>
    /// The base of every Corra service client, like <c>AmazonServiceClient</c>: credentials, the token
    /// exchange, retries, timeouts, errors and logging. Clients are thread-safe; create one per product and
    /// reuse it for the life of the application.
    /// </summary>
    public abstract class CorraServiceClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly bool _ownsHttp;
        private readonly CorraCredentials _credentials;
        private readonly TokenProvider _tokens;
        private readonly ILogger _logger;
        private readonly ILogger _requestLogger;
        private readonly ILogger _deprecationLogger;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _deprecationWarned =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly string _userAgent;
        private readonly Lazy<Uri> _serviceUrl;
        private bool _disposed;

        /// <summary>Creates the client. <paramref name="credentials"/> <c>null</c>: the default chain.</summary>
        protected CorraServiceClient(CorraCredentials? credentials, ClientConfig config)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            _credentials = credentials ?? FallbackCredentialsFactory.GetCredentials();
            var loggerFactory = config.LoggerFactory ?? CorraConfigs.LoggerFactory ?? NullLoggerFactory.Instance;
            _logger = loggerFactory.CreateLogger("Corra");
            _requestLogger = loggerFactory.CreateLogger("Corra.Request");
            _deprecationLogger = loggerFactory.CreateLogger("Corra.Deprecation");
            _userAgent = UserAgent.Build(config.ServiceId, config.ApiVersion, config.UserAgentSuffix);
            (_http, _ownsHttp) = CreateHttpClient(config);
            _tokens = new TokenProvider(_http, config, _logger, _userAgent);
            _serviceUrl = new Lazy<Uri>(config.DetermineServiceURL);
        }

        /// <summary>The client's settings.</summary>
        public ClientConfig Config { get; }

        /// <summary>The service's own error codes mapped to exception types (generated).</summary>
        protected virtual IReadOnlyDictionary<string, ServiceExceptionFactory>? ServiceExceptions => null;

        /// <summary>Sends one operation with retries and the token, and reads its answer. For generated code.</summary>
        protected internal Task<TResponse> InvokeAsync<TResponse>(OperationRequest request, Func<byte[], TResponse> unmarshal,
            CancellationToken cancellationToken)
            where TResponse : CorraWebServiceResponse =>
            InvokeAsync(request, (b, _) => unmarshal(b), cancellationToken);

        /// <summary>
        /// Sends one operation with retries and the token, and reads its answer; <paramref name="unmarshal"/> gets the
        /// body and the HTTP status (an operation may answer 200 with one body and 202 with another). For generated code.
        /// </summary>
        protected internal async Task<TResponse> InvokeAsync<TResponse>(OperationRequest request, Func<byte[], int, TResponse> unmarshal,
            CancellationToken cancellationToken)
            where TResponse : CorraWebServiceResponse
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            var op = request.Operation;
            if (op.Planned && !Config.EnablePlannedOperations)
            {
                throw new CorraOperationNotAvailableException(Config.ServiceName, op.Name);
            }

            var credentials = await _credentials.GetCredentialsAsync(cancellationToken).ConfigureAwait(false);
            var uri = BuildUri(_serviceUrl.Value, request);
            // One key per logical call, reused on every retry, so a retried create is never done twice.
            if (op.IdempotencyHeader != null && !request.Headers.ContainsKey(op.IdempotencyHeader))
            {
                request.Headers[op.IdempotencyHeader] = Guid.NewGuid().ToString();
            }
            var hasKey = op.IdempotencyHeader != null && request.Headers.ContainsKey(op.IdempotencyHeader);
            // 500/502/504 and read timeouts may come after Corra did the work: only retry what is safe to repeat.
            var retrySafe = op.Idempotent || hasKey;
            var invocationId = Guid.NewGuid().ToString();
            var maxAttempts = RetryPolicy.MaxAttempts(Config);
            string? rejectedToken = null;
            var refreshed = false;

            for (var attempt = 1; ; attempt++)
            {
                var token = await _tokens.GetTokenAsync(credentials, cancellationToken, rejectedToken).ConfigureAwait(false);
                using var message = new HttpRequestMessage(new HttpMethod(op.Method), uri);
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                message.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                message.Headers.TryAddWithoutValidation("Corra-Sdk-Invocation-Id", invocationId);
                message.Headers.TryAddWithoutValidation("Corra-Sdk-Request", $"attempt={attempt}; max={maxAttempts}");
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                message.Content = request.CreateContent();
                foreach (var h in request.Headers)
                {
                    // Content headers (Content-MD5, Content-Type…) belong on the body.
                    if (!message.Headers.TryAddWithoutValidation(h.Key, h.Value) && message.Content != null)
                    {
                        message.Content.Headers.Remove(h.Key);
                        message.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                }

                var watch = Stopwatch.StartNew();
                HttpResponseMessage? response = null;
                Exception? failure = null;
                var connectFailure = false;
                byte[] body = Array.Empty<byte>();
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCts.CancelAfter(Config.Timeout);
                try
                {
                    response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, attemptCts.Token).ConfigureAwait(false);
                    body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
                {
                    // Our read timeout fired: the request may have reached Corra. Cancelled without it: the handler's
                    // connect timeout, so nothing was sent.
                    connectFailure = !attemptCts.IsCancellationRequested;
                    failure = connectFailure
                        ? new TimeoutException($"No connection within {Config.ConnectTimeout.TotalSeconds:0} s.", e)
                        : new TimeoutException($"No answer within {Config.Timeout.TotalSeconds:0} s.", e);
                }
                catch (HttpRequestException e) { failure = e; connectFailure = RetryPolicy.IsConnectFailure(e); }
                catch (IOException e) { failure = e; connectFailure = RetryPolicy.IsConnectFailure(e); }

                using (response)
                {
                    if (failure != null)
                    {
                        _requestLogger.LogDebug("{Service} {Operation} {Method} {Path} failed after {Elapsed} ms (attempt {Attempt}/{Max}): {Error}",
                            Config.ServiceId, op.Name, op.Method, request.Path, watch.ElapsedMilliseconds, attempt, maxAttempts, failure.Message);
                        var mayRetry = (connectFailure || retrySafe) && request.CanRetry;
                        if (attempt < maxAttempts && mayRetry && await BackoffAsync(op, attempt, null, failure.Message, cancellationToken).ConfigureAwait(false))
                        {
                            continue;
                        }
                        var why = mayRetry || attempt >= maxAttempts ? "" : " (not retried: the request may have reached Corra and the call is not idempotent)";
                        throw new CorraClientException($"{Config.ServiceName} {op.Name}: no answer after {attempt} attempt(s): {failure.Message}{why}", failure);
                    }

                    var status = (int)response!.StatusCode;
                    var metadata = ResponseHeaders.Read(response, attempt);
                    _requestLogger.LogDebug("{Service} {Operation} {Method} {Path} -> {Status} in {Elapsed} ms (attempt {Attempt}/{Max}, request id {RequestId})",
                        Config.ServiceId, op.Name, op.Method, request.Path, status, watch.ElapsedMilliseconds, attempt, maxAttempts, metadata.RequestId);
                    if (metadata.Deprecation != null) WarnDeprecated(op, metadata.Deprecation);

                    if (status >= 200 && status < 300)
                    {
                        var result = unmarshal(body, status);
                        result.HttpStatusCode = response.StatusCode;
                        result.ContentLength = body.LongLength;
                        result.ResponseMetadata = metadata;
                        if (result is IHasResponseHeaders withHeaders) withHeaders.ReadHeaders(response);
                        return result;
                    }

                    var error = ParseError(body, response, metadata.RequestId);
                    if (status == 401 && string.Equals(error.Code, "TOKEN_EXPIRED", StringComparison.OrdinalIgnoreCase) && !refreshed)
                    {
                        // Once per call, and not counted as a retry: get a new token and send again.
                        refreshed = true;
                        rejectedToken = token;
                        attempt--;
                        _logger.LogDebug("{Service} {Operation}: token expired; renewing it and sending again", Config.ServiceId, op.Name);
                        continue;
                    }
                    var retryable = RetryPolicy.IsRetryableStatus(status, retrySafe) || (hasKey && RetryPolicy.IsKeyInUse(status, error.Code));
                    if (retryable && attempt < maxAttempts && request.CanRetry
                        && await BackoffAsync(op, attempt, RetryAfter(response, error), $"{status} {error.Code}", cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }
                    var ex = CommonExceptions.Create(ServiceExceptions, error.Message, error.Code, response.StatusCode, error.RequestId, error.Details);
                    error.RetryAfterSeconds ??= RetryPolicy.ReadRetryAfter(response) is TimeSpan ra ? (int?)Math.Ceiling(ra.TotalSeconds) : null;
                    ex.Fill(error, metadata);
                    throw ex;
                }
            }
        }

        private static TimeSpan? RetryAfter(HttpResponseMessage response, ErrorInfo error) =>
            RetryPolicy.ReadRetryAfter(response) ?? (error.RetryAfterSeconds is int s ? TimeSpan.FromSeconds(s) : (TimeSpan?)null);

        /// <summary>Waits before the next attempt; <c>false</c> when Corra asked for a wait longer than 120 s (do not retry).</summary>
        private async Task<bool> BackoffAsync(OperationInfo op, int attempt, TimeSpan? retryAfter, string reason, CancellationToken ct)
        {
            var wait = RetryPolicy.Wait(attempt + 1, Config, retryAfter);
            if (!wait.HasValue)
            {
                _logger.LogWarning("{Service} {Operation} failed ({Reason}); Corra asked to wait {RetryAfter} s, longer than the SDK waits ({Max} s): not retrying",
                    Config.ServiceId, op.Name, reason, (int)retryAfter!.Value.TotalSeconds, (int)RetryPolicy.MaxRetryAfter.TotalSeconds);
                return false;
            }
            _logger.LogWarning("{Service} {Operation} failed ({Reason}); retrying in {Delay} ms (attempt {Next})",
                Config.ServiceId, op.Name, reason, (int)wait.Value.TotalMilliseconds, attempt + 1);
            await RetryPolicy.Delay(wait.Value, ct).ConfigureAwait(false);
            return true;
        }

        /// <summary>One warning per client and operation, on the <c>Corra.Deprecation</c> logger category.</summary>
        private void WarnDeprecated(OperationInfo op, DeprecationInfo d)
        {
            if (!_deprecationWarned.TryAdd(op.Name, 0)) return;
            var text = $"{Config.ServiceName} {op.Name}: Corra marks this call deprecated" +
                       (d.Sunset != null ? $" (sunset {d.Sunset})" : "") +
                       (d.Link != null ? $"; see {d.Link}" : "");
            _deprecationLogger.LogWarning("{Message}", SecretRedactor.Redact(text));
        }

        private static Uri BuildUri(Uri baseUri, OperationRequest request)
        {
            var sb = new StringBuilder(baseUri.ToString().TrimEnd('/'));
            sb.Append(request.Path);
            for (var i = 0; i < request.Query.Count; i++)
            {
                sb.Append(i == 0 ? '?' : '&');
                sb.Append(Uri.EscapeDataString(request.Query[i].Key)).Append('=').Append(Uri.EscapeDataString(request.Query[i].Value));
            }
            return new Uri(sb.ToString());
        }

        /// <summary>
        /// Reads the Corra error envelope <c>{"error": {code, message, details, correlation_id}}</c>; an RFC 9457
        /// problem (<c>code</c>, <c>detail</c>, <c>request_id</c>, <c>errors[]</c>, <c>retryable</c>,
        /// <c>retry_after_seconds</c>, <c>required_permission</c>); and FastAPI's <c>{"detail": …}</c> (a 422 with a
        /// list of field errors is <c>REQUEST_VALIDATION_FAILED</c>). Otherwise the code is by HTTP status.
        /// </summary>
        internal static ErrorInfo ParseError(byte[] body, HttpResponseMessage response, string? requestId)
        {
            var status = (int)response.StatusCode;
            var info = new ErrorInfo { RequestId = requestId };
            string? code = null, message = null;
            try
            {
                if (body.Length > 0)
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                        {
                            code = Str(e, "code");
                            message = Str(e, "message");
                            if (e.TryGetProperty("details", out var d) && d.ValueKind != JsonValueKind.Null) info.Details = d.Clone();
                            info.RequestId ??= Str(e, "correlation_id");
                        }
                        else if (root.TryGetProperty("code", out _))
                        {
                            code = Str(root, "code");
                            info.Type = Str(root, "type");
                            info.Title = Str(root, "title");
                            info.Detail = Str(root, "detail");
                            info.Instance = Str(root, "instance");
                            message = info.Detail ?? info.Title ?? Str(root, "message");
                            info.RequestId ??= Str(root, "request_id");
                            info.RequiredPermission = Str(root, "required_permission");
                            if (root.TryGetProperty("retryable", out var r) && (r.ValueKind == JsonValueKind.True || r.ValueKind == JsonValueKind.False))
                            {
                                info.Retryable = r.GetBoolean();
                            }
                            if (root.TryGetProperty("retry_after_seconds", out var ras) && ras.ValueKind == JsonValueKind.Number && ras.TryGetInt32(out var secs) && secs >= 0)
                            {
                                info.RetryAfterSeconds = secs;
                            }
                            if (root.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                            {
                                var list = new List<ProblemFieldError>();
                                foreach (var fe in errs.EnumerateArray())
                                {
                                    if (fe.ValueKind == JsonValueKind.Object) list.Add(new ProblemFieldError(Str(fe, "pointer"), Str(fe, "code"), Str(fe, "message")));
                                }
                                info.Errors = list;
                            }
                            info.Details = root.Clone();
                        }
                        else if (root.TryGetProperty("detail", out var detail))
                        {
                            message = detail.ValueKind == JsonValueKind.String ? detail.GetString() : detail.GetRawText();
                            if (status == 422 && detail.ValueKind == JsonValueKind.Array) code = "REQUEST_VALIDATION_FAILED";
                            info.Details = root.Clone();
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
            info.Code = code ?? status switch
            {
                400 => "BAD_REQUEST",
                401 => "TOKEN_INVALID",
                403 => "PERMISSION_DENIED",
                404 => "NOT_FOUND",
                409 => "CONFLICT",
                413 => "PAYLOAD_TOO_LARGE",
                415 => "UNSUPPORTED_MEDIA_TYPE",
                422 => "VALIDATION_FAILED",
                429 => "RATE_LIMITED",
                503 => "DOWNSTREAM_UNAVAILABLE",
                _ => status >= 500 ? "INTERNAL_ERROR" : "HTTP_" + status,
            };
            info.Message = message ?? $"{status} {response.ReasonPhrase}".Trim();
            return info;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static (HttpClient, bool) CreateHttpClient(ClientConfig config)
        {
            if (config.HttpMessageHandler != null)
            {
                return (new HttpClient(config.HttpMessageHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }, true);
            }
#if NET8_0_OR_GREATER
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = config.ConnectTimeout,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
#else
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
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
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) => trust.Validate(cert, errors);
#else
                handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) => trust.Validate(cert, errors);
#endif
            }
            return (new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan }, true);
        }

        /// <summary>Releases the client's HTTP connections.</summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>Releases the client's HTTP connections.</summary>
        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;
            if (disposing && _ownsHttp) _http.Dispose();
        }
    }

    /// <summary>A response that reads headers the contract declares (generated).</summary>
    public interface IHasResponseHeaders
    {
        /// <summary>Reads the declared headers.</summary>
        void ReadHeaders(HttpResponseMessage response);
    }
}

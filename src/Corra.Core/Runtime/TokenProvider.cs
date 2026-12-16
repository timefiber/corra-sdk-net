using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Corra.Internal;
using Microsoft.Extensions.Logging;

namespace Corra
{
    /// <summary>
    /// Exchanges a Corra account access key for a bearer token (OAuth 2.0 client credentials,
    /// <c>client_secret_basic</c>, RFC 8707 <c>resource</c> per product) and caches one token per
    /// (token endpoint, product resource, access key). A token is renewed when fewer than 60 seconds are left,
    /// or at once after the product answers <c>401 TOKEN_EXPIRED</c>. Concurrent callers share one exchange.
    /// </summary>
    internal sealed class TokenProvider
    {
        internal static readonly TimeSpan RefreshWindow = TimeSpan.FromSeconds(60);

        // Process-wide, like the AWS SDK's credential caches: clients of the same product and key share a token.
        private static readonly ConcurrentDictionary<string, Slot> Cache = new ConcurrentDictionary<string, Slot>(StringComparer.Ordinal);

        // Tests replace the clock.
        internal static Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

        private readonly HttpClient _http;
        private readonly ClientConfig _config;
        private readonly ILogger _logger;
        private readonly string _userAgent;

        public TokenProvider(HttpClient http, ClientConfig config, ILogger logger, string userAgent)
        {
            _http = http;
            _config = config;
            _logger = logger;
            _userAgent = userAgent;
        }

        internal static void ClearCache() => Cache.Clear();

        /// <summary>A valid token. <paramref name="rejectedToken"/>: a token the product just refused as expired; never return it again.</summary>
        public async Task<string> GetTokenAsync(ImmutableCredentials credentials, CancellationToken cancellationToken, string? rejectedToken = null)
        {
            var endpoint = _config.DetermineTokenEndpoint();
            var key = endpoint + "|" + _config.Resource + "|" + credentials.AccessKeyId + "|" + Fingerprint(credentials.SecretAccessKey);
            var slot = Cache.GetOrAdd(key, _ => new Slot());

            if (slot.IsFresh(rejectedToken)) return slot.Token!;
            await slot.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (slot.IsFresh(rejectedToken)) return slot.Token!;
                var (token, lifetime) = await RequestAsync(endpoint, credentials, cancellationToken).ConfigureAwait(false);
                slot.Token = token;
                slot.ExpiresAt = Clock() + lifetime;
                _logger.LogDebug("Corra account token for {Resource} issued to access key {AccessKeyId}, valid {Seconds} s",
                    _config.Resource, credentials.AccessKeyId, (int)lifetime.TotalSeconds);
                return token;
            }
            finally
            {
                slot.Gate.Release();
            }
        }

        private async Task<(string Token, TimeSpan Lifetime)> RequestAsync(Uri endpoint, ImmutableCredentials credentials, CancellationToken cancellationToken)
        {
            var maxAttempts = RetryPolicy.MaxAttempts(_config);
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                // RFC 6749 §2.3.1: form-urlencode each part, then Basic.
                var basic = Uri.EscapeDataString(credentials.AccessKeyId) + ":" + Uri.EscapeDataString(credentials.SecretAccessKey);
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)));
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("grant_type", "client_credentials"),
                    new KeyValuePair<string, string>("resource", _config.Resource),
                });

                HttpResponseMessage? response = null;
                Exception? failure = null;
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCts.CancelAfter(_config.Timeout);
                byte[] body = Array.Empty<byte>();
                try
                {
                    response = await _http.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
                    body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
                {
                    failure = new TimeoutException($"The token endpoint did not answer within {_config.Timeout.TotalSeconds:0} s.", e);
                }
                catch (HttpRequestException e) { failure = e; }
                catch (IOException e) { failure = e; }

                using (response)
                {
                    if (failure != null)
                    {
                        // The token exchange changes nothing: retry-safe, like a GET.
                        if (attempt < maxAttempts && await WaitAsync(attempt, null, failure.Message, cancellationToken).ConfigureAwait(false))
                        {
                            continue;
                        }
                        throw new CorraClientException($"Could not reach the Corra account token endpoint {endpoint.Host} after {attempt} attempt(s): {failure.Message}", failure);
                    }

                    var status = (int)response!.StatusCode;
                    var requestId = Header(response, "X-Request-Id");
                    if (status >= 200 && status < 300)
                    {
                        return ParseToken(body, requestId, response.StatusCode);
                    }
                    if (RetryPolicy.IsRetryableStatus(status, retrySafe: true) && attempt < maxAttempts
                        && await WaitAsync(attempt, response, $"HTTP {status}", cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }
                    var (code, description) = ParseOAuthError(body, status);
                    var hint = code == "invalid_client"
                        ? " The access key ID or secret is wrong, or the key was revoked or has expired."
                        : code == "invalid_target"
                            ? $" The access key holds no role in {_config.ServiceName}: assign one in Corra home (Organisation > Access keys)."
                            : string.Empty;
                    throw new CorraAuthenticationException(
                        $"The Corra account refused access key {credentials.AccessKeyId} for {_config.ServiceName}: {code}" +
                        (string.IsNullOrEmpty(description) ? "." : $" ({description}).") + hint,
                        code, response.StatusCode, requestId);
                }
            }
        }

        /// <summary>Waits before the next attempt; <c>false</c> when Corra asked for a wait longer than 120 s (do not retry).</summary>
        private async Task<bool> WaitAsync(int attempt, HttpResponseMessage? response, string reason, CancellationToken ct)
        {
            var wait = RetryPolicy.Wait(attempt + 1, _config, RetryPolicy.ReadRetryAfter(response));
            if (!wait.HasValue) return false;
            var delay = wait.Value;
            _logger.LogWarning("Corra account token request failed ({Reason}); retrying in {Delay} ms (attempt {Next})", reason, (int)delay.TotalMilliseconds, attempt + 1);
            await RetryPolicy.Delay(delay, ct).ConfigureAwait(false);
            return true;
        }

        private static (string, TimeSpan) ParseToken(byte[] body, string? requestId, HttpStatusCode status)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var token = root.GetProperty("access_token").GetString();
                if (string.IsNullOrEmpty(token)) throw new FormatException("empty access_token");
                if (root.TryGetProperty("token_type", out var tt) && !string.Equals(tt.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase))
                {
                    throw new FormatException("token_type is not Bearer");
                }
                var seconds = root.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 300;
                return (token!, TimeSpan.FromSeconds(Math.Max(1, seconds)));
            }
            catch (Exception e) when (e is JsonException || e is FormatException || e is KeyNotFoundException || e is InvalidOperationException)
            {
                throw new CorraServiceException("The Corra account token endpoint gave an answer the SDK cannot read.", "INVALID_TOKEN_RESPONSE", status, requestId, null, e);
            }
        }

        private static (string, string?) ParseOAuthError(byte[] body, int status)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String)
                    {
                        var desc = root.TryGetProperty("error_description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                        return (err.GetString()!, desc);
                    }
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("code", out var c))
                    {
                        return (c.GetString() ?? "invalid_request", err.TryGetProperty("message", out var m) ? m.GetString() : null);
                    }
                }
            }
            catch (JsonException)
            {
            }
            return (status == 401 ? "invalid_client" : status == 429 ? "rate_limited" : "HTTP_" + status, null);
        }

        private static string? Header(HttpResponseMessage r, string name) =>
            r.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;

        private static string Fingerprint(string secret)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(secret)));
        }

        private sealed class Slot
        {
            public readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
            public volatile string? Token;
            public DateTimeOffset ExpiresAt;

            public bool IsFresh(string? rejected) =>
                Token != null && !string.Equals(Token, rejected, StringComparison.Ordinal) && ExpiresAt - Clock() > RefreshWindow;
        }
    }
}

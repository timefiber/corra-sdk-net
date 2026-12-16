using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Corra.Mcp
{
    /// <summary>What discovery found for a Warehouse MCP endpoint.</summary>
    public sealed class WarehouseMcpEndpoint
    {
        /// <summary>The MCP endpoint, canonical: the RFC 8707 resource and the token audience.</summary>
        public Uri Resource { get; set; } = null!;

        /// <summary>The authorization server's issuer: the client assertion's <c>aud</c>.</summary>
        public string Issuer { get; set; } = "";

        /// <summary>The token endpoint.</summary>
        public Uri TokenEndpoint { get; set; } = null!;

        /// <summary>The scopes the authorization server issues (<c>warehouse:metrics</c>, <c>warehouse:sql</c>).</summary>
        public IReadOnlyList<string> ScopesSupported { get; set; } = Array.Empty<string>();

        /// <summary>How workloads may authenticate (<c>private_key_jwt</c>, and <c>self_signed_tls_client_auth</c> where mTLS is offered).</summary>
        public IReadOnlyList<string> TokenEndpointAuthMethodsSupported { get; set; } = Array.Empty<string>();

        /// <summary>The assertion algorithms the server accepts.</summary>
        public IReadOnlyList<string> TokenEndpointAuthSigningAlgValuesSupported { get; set; } = Array.Empty<string>();

        /// <summary>Whether the endpoint offers mTLS (certificate-bound tokens).</summary>
        public bool Mtls { get; set; }
    }

    /// <summary>
    /// A Warehouse MCP workload's access tokens: OAuth 2.0 client credentials at the discovered token endpoint, with a
    /// <c>private_key_jwt</c> assertion (or the client certificate alone, mTLS). A token is reused until less than
    /// min(60 s, half its lifetime) is left; one request at a time asks for a new one. There is no refresh token: a new
    /// token takes a new assertion. Thread-safe.
    /// </summary>
    public sealed class WarehouseMcpTokenProvider
    {
        private const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
        private readonly Uri _resource;
        private readonly string _clientId;
        private readonly WarehouseMcpSigningKey? _key;
        private readonly string? _scope;
        private readonly HttpClient _http;
        private readonly TimeSpan _assertionLifetime;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly object _sync = new object();
        private WarehouseMcpEndpoint? _endpoint;
        private string? _token;
        private DateTimeOffset _refreshAt;
        private int _tokenRequests;

        /// <summary>Creates the provider.</summary>
        /// <param name="resource">The MCP endpoint (the workload's Audience).</param>
        /// <param name="clientId">The workload's client ID.</param>
        /// <param name="signingKey">Its signing key; <c>null</c> for mTLS (the HTTP client must then present the certificate).</param>
        /// <param name="scope">Space-separated scopes, or <c>null</c> for every scope the workload holds.</param>
        /// <param name="http">The HTTP client for discovery and the token endpoint (without the MCP bearer handler).</param>
        /// <param name="assertionLifetime">How long each assertion lives (at most 5 minutes; default 2).</param>
        public WarehouseMcpTokenProvider(Uri resource, string clientId, WarehouseMcpSigningKey? signingKey, string? scope, HttpClient http,
            TimeSpan? assertionLifetime = null)
        {
            _resource = new Uri(McpDiscovery.Canonical(resource ?? throw new ArgumentNullException(nameof(resource))));
            _clientId = clientId ?? throw new ArgumentNullException(nameof(clientId));
            _key = signingKey;
            _scope = string.IsNullOrWhiteSpace(scope) ? null : scope!.Trim();
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _assertionLifetime = assertionLifetime ?? TimeSpan.FromMinutes(2);
        }

        /// <summary>The clock (tests replace it).</summary>
        internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

        /// <summary>How many token requests this provider has made.</summary>
        internal int TokenRequests => Volatile.Read(ref _tokenRequests);

        /// <summary>The endpoint's metadata, discovered once and cached.</summary>
        public async Task<WarehouseMcpEndpoint> GetEndpointAsync(CancellationToken cancellationToken = default)
        {
            var known = Volatile.Read(ref _endpoint);
            if (known != null) return known;
            var found = await WarehouseMcp.DiscoverAsync(_resource, _http, mtls: _key == null, cancellationToken).ConfigureAwait(false);
            Interlocked.CompareExchange(ref _endpoint, found, null);
            return _endpoint!;
        }

        /// <summary>A valid access token: the cached one, or a new one.</summary>
        public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            var token = Fresh();
            if (token != null) return token;
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                token = Fresh();
                if (token != null) return token;
                return await RequestTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Drops the cached token if it is <paramref name="token"/> (or whatever is cached, when <c>null</c>): the endpoint refused it.</summary>
        public void Invalidate(string? token = null)
        {
            lock (_sync)
            {
                if (token == null || token == _token) _token = null;
            }
        }

        private string? Fresh()
        {
            lock (_sync)
            {
                return _token != null && Clock() < _refreshAt ? _token : null;
            }
        }

        private async Task<string> RequestTokenAsync(CancellationToken ct)
        {
            var endpoint = await GetEndpointAsync(ct).ConfigureAwait(false);
            var form = new List<KeyValuePair<string, string>> { new("grant_type", "client_credentials") };
            if (_key != null)
            {
                form.Add(new("client_assertion_type", AssertionType));
                form.Add(new("client_assertion", _key.CreateClientAssertion(_clientId, endpoint.Issuer, Clock(), _assertionLifetime)));
            }
            else
            {
                form.Add(new("client_id", _clientId));
            }
            form.Add(new("resource", McpDiscovery.Canonical(endpoint.Resource)));
            if (_scope != null) form.Add(new("scope", _scope));

            Interlocked.Increment(ref _tokenRequests);
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
                request.Headers.Accept.ParseAdd("application/json");
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new CorraClientException($"Could not reach the Warehouse MCP token endpoint {endpoint.TokenEndpoint}: {e.Message}", e);
            }
            using (response)
            {
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var requestId = response.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
                JsonDocument? doc = null;
                try { doc = JsonDocument.Parse(body); } catch (JsonException) { }
                using (doc)
                {
                    var root = doc?.RootElement;
                    if (!response.IsSuccessStatusCode)
                    {
                        int? retryAfter = null;
                        if (response.Headers.RetryAfter?.Delta is TimeSpan d) retryAfter = (int)d.TotalSeconds;
                        else if (response.Headers.TryGetValues("Retry-After", out var ra)
                                 && int.TryParse(ra.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs)) retryAfter = secs;
                        string? error = null, description = null;
                        if (root is JsonElement r && r.ValueKind == JsonValueKind.Object)
                        {
                            error = McpDiscovery.Str(r, "error");
                            description = McpDiscovery.Str(r, "error_description");
                        }
                        throw WarehouseMcpErrors.FromTokenError((int)response.StatusCode, error, description, requestId, retryAfter);
                    }
                    if (root is not JsonElement ok || ok.ValueKind != JsonValueKind.Object || McpDiscovery.Str(ok, "access_token") is not string token)
                    {
                        throw new CorraClientException($"The Warehouse MCP token endpoint answered HTTP {(int)response.StatusCode} without an access token.");
                    }
                    var lifetime = ok.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 600;
                    var margin = Math.Min(60, lifetime / 2);
                    lock (_sync)
                    {
                        _token = token;
                        _refreshAt = Clock() + TimeSpan.FromSeconds(lifetime - margin);
                    }
                    return token;
                }
            }
        }
    }

    /// <summary>Corra Warehouse MCP discovery.</summary>
    public static class WarehouseMcp
    {
        /// <summary>
        /// Discovers a Warehouse MCP endpoint: its protected-resource metadata, then its authorization server's metadata,
        /// checking the server takes client credentials with <c>private_key_jwt</c> (or, for <paramref name="mtls"/>,
        /// <c>self_signed_tls_client_auth</c>).
        /// </summary>
        /// <exception cref="McpDiscoveryException">The metadata is missing, malformed, or names another resource or issuer.</exception>
        public static async Task<WarehouseMcpEndpoint> DiscoverAsync(Uri mcpUrl, HttpClient http, bool mtls = false, CancellationToken cancellationToken = default)
        {
            var (prm, asm) = await McpDiscovery.DiscoverAsync(mcpUrl, http, cancellationToken).ConfigureAwait(false);
            if (asm.GrantTypesSupported.Count > 0 && !asm.GrantTypesSupported.Contains("client_credentials"))
            {
                throw new McpDiscoveryException($"The authorization server {asm.Issuer} does not take client credentials: is {mcpUrl} a Corra Warehouse MCP endpoint?");
            }
            var method = mtls ? "self_signed_tls_client_auth" : "private_key_jwt";
            if (asm.TokenEndpointAuthMethodsSupported.Count > 0 && !asm.TokenEndpointAuthMethodsSupported.Contains(method))
            {
                throw new McpDiscoveryException(mtls
                    ? $"The Warehouse MCP endpoint {mcpUrl} does not offer client certificates (mTLS): sign in with a private key instead."
                    : $"The authorization server {asm.Issuer} does not take private_key_jwt.");
            }
            return new WarehouseMcpEndpoint
            {
                Resource = new Uri(McpDiscovery.Canonical(mcpUrl)),
                Issuer = asm.Issuer,
                TokenEndpoint = asm.TokenEndpoint,
                ScopesSupported = asm.ScopesSupported,
                TokenEndpointAuthMethodsSupported = asm.TokenEndpointAuthMethodsSupported,
                TokenEndpointAuthSigningAlgValuesSupported = asm.TokenEndpointAuthSigningAlgValuesSupported,
                Mtls = asm.TlsClientCertificateBoundAccessTokens,
            };
        }
    }
}

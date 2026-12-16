using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Corra.Mcp
{
    /// <summary>Discovery found no usable metadata: an answer that is not 2xx JSON, or one that names another resource or issuer.</summary>
    public class McpDiscoveryException : CorraClientException
    {
        /// <summary>Creates the exception.</summary>
        public McpDiscoveryException(string message, Exception? innerException = null) : base(message, innerException)
        {
        }
    }

    /// <summary>OAuth 2.0 protected-resource metadata of an MCP endpoint (RFC 9728).</summary>
    public sealed class ProtectedResourceMetadata
    {
        /// <summary>The resource, exactly as the server names it.</summary>
        public string Resource { get; set; } = "";

        /// <summary>The authorization servers (issuers) for the resource; the first is used.</summary>
        public IReadOnlyList<string> AuthorizationServers { get; set; } = Array.Empty<string>();

        /// <summary>The scopes the resource takes.</summary>
        public IReadOnlyList<string> ScopesSupported { get; set; } = Array.Empty<string>();

        /// <summary>How the bearer token is sent (<c>header</c>).</summary>
        public IReadOnlyList<string> BearerMethodsSupported { get; set; } = Array.Empty<string>();
    }

    /// <summary>OAuth 2.0 authorization-server metadata (RFC 8414): the members Corra's MCP servers publish.</summary>
    public sealed class AuthorizationServerMetadata
    {
        /// <summary><c>issuer</c>.</summary>
        public string Issuer { get; set; } = "";

        /// <summary><c>token_endpoint</c>.</summary>
        public Uri TokenEndpoint { get; set; } = null!;

        /// <summary><c>authorization_endpoint</c> (the Warehouse MCP publishes one only because clients require it; it never authorizes).</summary>
        public Uri? AuthorizationEndpoint { get; set; }

        /// <summary><c>registration_endpoint</c> (RFC 7591), when there is one.</summary>
        public Uri? RegistrationEndpoint { get; set; }

        /// <summary><c>revocation_endpoint</c> (RFC 7009), when there is one.</summary>
        public Uri? RevocationEndpoint { get; set; }

        /// <summary><c>jwks_uri</c>.</summary>
        public Uri? JwksUri { get; set; }

        /// <summary><c>scopes_supported</c>.</summary>
        public IReadOnlyList<string> ScopesSupported { get; set; } = Array.Empty<string>();

        /// <summary><c>grant_types_supported</c>; empty when not published.</summary>
        public IReadOnlyList<string> GrantTypesSupported { get; set; } = Array.Empty<string>();

        /// <summary><c>token_endpoint_auth_methods_supported</c>; empty when not published.</summary>
        public IReadOnlyList<string> TokenEndpointAuthMethodsSupported { get; set; } = Array.Empty<string>();

        /// <summary><c>token_endpoint_auth_signing_alg_values_supported</c>.</summary>
        public IReadOnlyList<string> TokenEndpointAuthSigningAlgValuesSupported { get; set; } = Array.Empty<string>();

        /// <summary><c>code_challenge_methods_supported</c> (PKCE).</summary>
        public IReadOnlyList<string> CodeChallengeMethodsSupported { get; set; } = Array.Empty<string>();

        /// <summary><c>tls_client_certificate_bound_access_tokens</c> (RFC 8705): the endpoint offers mTLS.</summary>
        public bool TlsClientCertificateBoundAccessTokens { get; set; }
    }

    /// <summary>
    /// MCP endpoint discovery: protected-resource metadata (RFC 9728, path insertion), then the authorization server's
    /// metadata (RFC 8414), each checked against what it must name.
    /// </summary>
    public static class McpDiscovery
    {
        /// <summary>The canonical form of an MCP endpoint URL: lower-case scheme and host, no trailing slash, no fragment.</summary>
        public static string Canonical(Uri url)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            var port = url.IsDefaultPort ? "" : ":" + url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var path = url.AbsolutePath.TrimEnd('/');
            return url.Scheme.ToLowerInvariant() + "://" + url.Host.ToLowerInvariant() + port + path + url.Query;
        }

        /// <summary><c>{origin}/.well-known/oauth-protected-resource{path}</c> for a resource (RFC 9728 §3.1).</summary>
        public static Uri ProtectedResourceMetadataUrl(Uri resource) => WellKnown(resource, "oauth-protected-resource");

        /// <summary><c>{origin}/.well-known/oauth-authorization-server{path}</c> for an issuer (RFC 8414 §3.1).</summary>
        public static Uri AuthorizationServerMetadataUrl(Uri issuer) => WellKnown(issuer, "oauth-authorization-server");

        /// <summary>Reads a resource's protected-resource metadata and checks it names this resource.</summary>
        public static async Task<ProtectedResourceMetadata> GetProtectedResourceMetadataAsync(Uri resource, HttpClient http, CancellationToken cancellationToken = default)
        {
            var url = ProtectedResourceMetadataUrl(resource);
            using var doc = await GetJsonAsync(http, url, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var named = Str(root, "resource");
            if (named == null || !Uri.TryCreate(named, UriKind.Absolute, out var namedUri) || Canonical(namedUri) != Canonical(resource))
            {
                throw new McpDiscoveryException($"The protected-resource metadata at {url} names the resource '{named}', not {Canonical(resource)}.");
            }
            var servers = List(root, "authorization_servers");
            if (servers.Count == 0) throw new McpDiscoveryException($"The protected-resource metadata at {url} names no authorization server.");
            return new ProtectedResourceMetadata
            {
                Resource = named,
                AuthorizationServers = servers,
                ScopesSupported = List(root, "scopes_supported"),
                BearerMethodsSupported = List(root, "bearer_methods_supported"),
            };
        }

        /// <summary>Reads an authorization server's metadata and checks its <c>issuer</c> is exactly <paramref name="issuer"/> (a trailing slash aside).</summary>
        public static async Task<AuthorizationServerMetadata> GetAuthorizationServerMetadataAsync(Uri issuer, HttpClient http, CancellationToken cancellationToken = default)
        {
            var url = AuthorizationServerMetadataUrl(issuer);
            using var doc = await GetJsonAsync(http, url, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var named = Str(root, "issuer");
            if (named == null || named.TrimEnd('/') != issuer.OriginalString.TrimEnd('/'))
            {
                throw new McpDiscoveryException($"The authorization-server metadata at {url} names the issuer '{named}', not {issuer.OriginalString}.");
            }
            var token = Str(root, "token_endpoint");
            if (token == null || !Uri.TryCreate(token, UriKind.Absolute, out var tokenUri))
            {
                throw new McpDiscoveryException($"The authorization-server metadata at {url} has no token_endpoint.");
            }
            return new AuthorizationServerMetadata
            {
                Issuer = named,
                TokenEndpoint = tokenUri,
                AuthorizationEndpoint = OptUri(root, "authorization_endpoint"),
                RegistrationEndpoint = OptUri(root, "registration_endpoint"),
                RevocationEndpoint = OptUri(root, "revocation_endpoint"),
                JwksUri = OptUri(root, "jwks_uri"),
                ScopesSupported = List(root, "scopes_supported"),
                GrantTypesSupported = List(root, "grant_types_supported"),
                TokenEndpointAuthMethodsSupported = List(root, "token_endpoint_auth_methods_supported"),
                TokenEndpointAuthSigningAlgValuesSupported = List(root, "token_endpoint_auth_signing_alg_values_supported"),
                CodeChallengeMethodsSupported = List(root, "code_challenge_methods_supported"),
                TlsClientCertificateBoundAccessTokens = root.TryGetProperty("tls_client_certificate_bound_access_tokens", out var b) && b.ValueKind == JsonValueKind.True,
            };
        }

        /// <summary>Both documents for an MCP endpoint: its protected-resource metadata, then its first authorization server's.</summary>
        public static async Task<(ProtectedResourceMetadata Resource, AuthorizationServerMetadata AuthorizationServer)> DiscoverAsync(
            Uri resource, HttpClient http, CancellationToken cancellationToken = default)
        {
            var prm = await GetProtectedResourceMetadataAsync(resource, http, cancellationToken).ConfigureAwait(false);
            if (!Uri.TryCreate(prm.AuthorizationServers[0], UriKind.Absolute, out var issuer))
            {
                throw new McpDiscoveryException($"The authorization server '{prm.AuthorizationServers[0]}' is not an absolute URL.");
            }
            var asm = await GetAuthorizationServerMetadataAsync(issuer, http, cancellationToken).ConfigureAwait(false);
            return (prm, asm);
        }

        private static Uri WellKnown(Uri url, string name)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            var path = url.AbsolutePath.TrimEnd('/');
            var port = url.IsDefaultPort ? "" : ":" + url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new Uri($"{url.Scheme}://{url.Host}{port}/.well-known/{name}{path}");
        }

        private static async Task<JsonDocument> GetJsonAsync(HttpClient http, Uri url, CancellationToken ct)
        {
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/json");
                response = await http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new McpDiscoveryException($"Could not read {url}: {e.Message}", e);
            }
            using (response)
            {
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new McpDiscoveryException($"{url} answered HTTP {(int)response.StatusCode}; is this a Corra MCP endpoint?");
                }
                try
                {
                    var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        doc.Dispose();
                        throw new McpDiscoveryException($"{url} did not answer a JSON object.");
                    }
                    return doc;
                }
                catch (JsonException e)
                {
                    throw new McpDiscoveryException($"{url} did not answer JSON.", e);
                }
            }
        }

        internal static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static Uri? OptUri(JsonElement e, string name) =>
            Str(e, name) is string s && Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : null;

        private static IReadOnlyList<string> List(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();
    }
}

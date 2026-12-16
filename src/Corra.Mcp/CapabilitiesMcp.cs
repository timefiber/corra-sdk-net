using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Corra.Mcp
{
    /// <summary>What discovery found for a Corra Capabilities MCP server URL.</summary>
    public sealed class CapabilitiesMcpEndpoint
    {
        /// <summary>The server URL: the RFC 8707 resource a host asks tokens for (exactly).</summary>
        public Uri Resource { get; set; } = null!;

        /// <summary>The authorization server's issuer.</summary>
        public string Issuer { get; set; } = "";

        /// <summary>Where the person is sent to consent (authorization code with PKCE S256).</summary>
        public Uri? AuthorizationEndpoint { get; set; }

        /// <summary>The token endpoint (authorization code and refresh, public clients).</summary>
        public Uri TokenEndpoint { get; set; } = null!;

        /// <summary>Dynamic client registration (RFC 7591), with an initial access token Timefiber issued for an approved host.</summary>
        public Uri? RegistrationEndpoint { get; set; }

        /// <summary>Token revocation (RFC 7009).</summary>
        public Uri? RevocationEndpoint { get; set; }

        /// <summary>The scopes (<c>corra.capabilities</c>).</summary>
        public IReadOnlyList<string> ScopesSupported { get; set; } = Array.Empty<string>();

        /// <summary>The PKCE methods (<c>S256</c>).</summary>
        public IReadOnlyList<string> CodeChallengeMethodsSupported { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// Helpers for the Corra Capabilities MCP, where an approved assistant acts AS A PERSON in one Corra workspace with that
    /// person's consent. There is no headless sign-in: the person consents in Corra Data Warehouse and signs in to Corra, through
    /// the OAuth 2.1 authorization code flow with PKCE that MCP hosts (and the official MCP SDK's
    /// <c>HttpClientTransportOptions.OAuth</c>) run. The SDK helps with the server URLs and discovery; the integrator reference
    /// is tf-corra-capabilities-mcp <c>docs/REFERENCE.md</c>. Workloads that act as themselves use the Warehouse MCP
    /// (<see cref="CorraWarehouseMcpClient"/>).
    /// </summary>
    public static class CapabilitiesMcp
    {
        /// <summary>The one OAuth scope (<c>corra.capabilities</c>); tools are granted by the person's consent, not by scopes.</summary>
        public const string Scope = "corra.capabilities";

        private static readonly Regex WorkspaceId = new Regex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// A server URL: <c>{origin}/mcp</c> (the person picks the workspace on the consent page) or, with a workspace,
        /// <c>{origin}/mcp/w/{workspaceId}</c> (fixed: one workspace per connection).
        /// </summary>
        public static Uri ServerUrl(string origin, string? workspaceId = null)
        {
            if (!Uri.TryCreate(origin ?? "", UriKind.Absolute, out var o) || (o.Scheme != "https" && o.Scheme != "http"))
            {
                throw new ArgumentException($"'{origin}' is not an absolute https origin.", nameof(origin));
            }
            var port = o.IsDefaultPort ? "" : ":" + o.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var basis = o.Scheme.ToLowerInvariant() + "://" + o.Host.ToLowerInvariant() + port + "/mcp";
            if (workspaceId == null) return new Uri(basis);
            if (!WorkspaceId.IsMatch(workspaceId))
            {
                throw new ArgumentException($"'{workspaceId}' is not a Corra workspace ID ([A-Za-z0-9][A-Za-z0-9_-]{{0,63}}).", nameof(workspaceId));
            }
            return new Uri(basis + "/w/" + workspaceId);
        }

        /// <summary>
        /// The Capabilities MCP server URL configured for a profile: <c>CORRA_MCP_CAPABILITIES_URL</c>, else
        /// <c>mcp_capabilities_url</c> in <c>~/.corra/config</c>; <c>null</c> when neither is set.
        /// </summary>
        public static Uri? ResolveServerUrl(string? profile = null)
        {
            var v = Environment.GetEnvironmentVariable("CORRA_MCP_CAPABILITIES_URL");
            if (string.IsNullOrWhiteSpace(v))
            {
                v = CorraProfileStore.GetConfigValue(string.IsNullOrWhiteSpace(profile) ? CorraProfileStore.DefaultProfileName : profile!, "mcp_capabilities_url");
            }
            if (string.IsNullOrWhiteSpace(v)) return null;
            if (!Uri.TryCreate(v!.Trim(), UriKind.Absolute, out var u)) throw new CorraClientException($"The Capabilities MCP URL '{v}' is not an absolute URL.");
            return u;
        }

        /// <summary>
        /// Discovers a Capabilities MCP server URL: its protected-resource metadata (checked to name this URL) and its
        /// authorization server's metadata, for a host that runs the authorization code flow itself.
        /// </summary>
        public static async Task<CapabilitiesMcpEndpoint> DiscoverAsync(Uri serverUrl, HttpClient? http = null, CancellationToken cancellationToken = default)
        {
            var own = http == null;
            http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            try
            {
                var (prm, asm) = await McpDiscovery.DiscoverAsync(serverUrl, http, cancellationToken).ConfigureAwait(false);
                return new CapabilitiesMcpEndpoint
                {
                    Resource = new Uri(McpDiscovery.Canonical(serverUrl)),
                    Issuer = asm.Issuer,
                    AuthorizationEndpoint = asm.AuthorizationEndpoint,
                    TokenEndpoint = asm.TokenEndpoint,
                    RegistrationEndpoint = asm.RegistrationEndpoint,
                    RevocationEndpoint = asm.RevocationEndpoint,
                    ScopesSupported = asm.ScopesSupported.Count > 0 ? asm.ScopesSupported : prm.ScopesSupported,
                    CodeChallengeMethodsSupported = asm.CodeChallengeMethodsSupported,
                };
            }
            finally
            {
                if (own) http.Dispose();
            }
        }
    }
}

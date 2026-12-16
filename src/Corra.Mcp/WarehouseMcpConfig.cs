using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace Corra.Mcp
{
    /// <summary>
    /// Settings of a Corra Warehouse MCP workload, like a service client's config. Every setting comes from, in order: what
    /// you set in code; its environment variable (<c>CORRA_MCP_WAREHOUSE_URL</c>, <c>CORRA_MCP_WAREHOUSE_CLIENT_ID</c>,
    /// <c>CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE</c>, <c>CORRA_MCP_WAREHOUSE_SIGNING_ALGORITHM</c>, <c>CORRA_MCP_WAREHOUSE_SCOPE</c>,
    /// <c>CORRA_MCP_WAREHOUSE_CLIENT_CERT_FILE</c>, <c>CORRA_MCP_WAREHOUSE_CLIENT_CERT_KEY_FILE</c>); the same key in lower case
    /// without <c>CORRA_</c> in the profile of <c>~/.corra/config</c> (for example <c>mcp_warehouse_url</c>). The CA bundle and
    /// timeouts are the SDK's usual <c>CORRA_CA_BUNDLE</c>, <c>CORRA_CONNECT_TIMEOUT</c> and <c>CORRA_READ_TIMEOUT</c>.
    /// The three values a workload needs are on its <b>Identity</b> panel in Corra Data Warehouse (Warehouse MCP).
    /// </summary>
    public sealed class WarehouseMcpConfig
    {
        private string? _serviceUrl;
        private string? _clientId;
        private string? _privateKeyFile;
        private string? _signingAlgorithm;
        private string? _scope;
        private string? _clientCertificateFile;
        private string? _clientCertificateKeyFile;
        private string? _caBundle;
        private TimeSpan? _timeout;
        private TimeSpan? _connectTimeout;

        /// <summary>The profile whose <c>~/.corra/config</c> settings apply (default <c>CORRA_PROFILE</c>, else <c>default</c>).</summary>
        public string? Profile { get; set; }

        /// <summary>
        /// The Warehouse MCP endpoint: the workload's <b>Audience</b>, <c>https://&lt;host&gt;/mcp</c>
        /// (<c>CORRA_MCP_WAREHOUSE_URL</c> / <c>mcp_warehouse_url</c>). It is also the RFC 8707 resource tokens are asked for.
        /// </summary>
        public string? ServiceURL
        {
            get => _serviceUrl ?? Setting("url");
            set => _serviceUrl = value;
        }

        /// <summary>The workload's <b>Client ID</b>, <c>wid_…</c> (<c>CORRA_MCP_WAREHOUSE_CLIENT_ID</c> / <c>mcp_warehouse_client_id</c>).</summary>
        public string? ClientId
        {
            get => _clientId ?? Setting("client_id");
            set => _clientId = value;
        }

        /// <summary>
        /// The PKCS#8 PEM file of the private key whose PUBLIC key was registered: P-256 or RSA of at least 2048 bits
        /// (<c>CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE</c> / <c>mcp_warehouse_private_key_file</c>). Reading a PEM file needs .NET 8;
        /// on .NET Standard 2.0 set <see cref="SigningKey"/>.
        /// </summary>
        public string? PrivateKeyFile
        {
            get => _privateKeyFile ?? Setting("private_key_file");
            set => _privateKeyFile = value;
        }

        /// <summary>The signing key in code (from a key vault, for example); it wins over <see cref="PrivateKeyFile"/>.</summary>
        public WarehouseMcpSigningKey? SigningKey { get; set; }

        /// <summary>
        /// The assertion's <c>alg</c> (<c>CORRA_MCP_WAREHOUSE_SIGNING_ALGORITHM</c> / <c>mcp_warehouse_signing_algorithm</c>):
        /// <c>ES256</c> for P-256, <c>RS256</c> (default) or <c>PS256</c> for RSA. Default: from the key.
        /// </summary>
        public string? SigningAlgorithm
        {
            get => _signingAlgorithm ?? Setting("signing_algorithm");
            set => _signingAlgorithm = value;
        }

        /// <summary>
        /// The scopes to ask for, space-separated (<c>CORRA_MCP_WAREHOUSE_SCOPE</c> / <c>mcp_warehouse_scope</c>). Default none:
        /// every scope the workload holds. When set it must include <c>warehouse:metrics</c>.
        /// </summary>
        public string? Scope
        {
            get => _scope ?? Setting("scope");
            set => _scope = value;
        }

        /// <summary>
        /// mTLS, where the endpoint offers it: the PEM client certificate whose thumbprint was registered
        /// (<c>CORRA_MCP_WAREHOUSE_CLIENT_CERT_FILE</c> / <c>mcp_warehouse_client_cert_file</c>). Without a private key the
        /// workload then authenticates with the certificate alone (<c>self_signed_tls_client_auth</c>). Needs .NET 8, or
        /// <see cref="ClientCertificate"/>.
        /// </summary>
        public string? ClientCertificateFile
        {
            get => _clientCertificateFile ?? Setting("client_cert_file");
            set => _clientCertificateFile = value;
        }

        /// <summary>The certificate's PKCS#8 PEM key (<c>CORRA_MCP_WAREHOUSE_CLIENT_CERT_KEY_FILE</c> / <c>mcp_warehouse_client_cert_key_file</c>).</summary>
        public string? ClientCertificateKeyFile
        {
            get => _clientCertificateKeyFile ?? Setting("client_cert_key_file");
            set => _clientCertificateKeyFile = value;
        }

        /// <summary>The client certificate in code (with its private key); it wins over <see cref="ClientCertificateFile"/>.</summary>
        public X509Certificate2? ClientCertificate { get; set; }

        /// <summary>A PEM file of extra certificate authorities to trust (<c>CORRA_CA_BUNDLE</c> / <c>ca_bundle</c>).</summary>
        public string? CaBundle
        {
            get => _caBundle ?? Env("CORRA_CA_BUNDLE") ?? Profiled("ca_bundle");
            set => _caBundle = value;
        }

        /// <summary>Each request's time limit (<c>CORRA_READ_TIMEOUT</c> / <c>read_timeout</c>, seconds; default 120: queries may wait).</summary>
        public TimeSpan Timeout
        {
            get => _timeout ?? Seconds("CORRA_READ_TIMEOUT", "read_timeout") ?? TimeSpan.FromSeconds(120);
            set => _timeout = value;
        }

        /// <summary>The time limit to open a connection (<c>CORRA_CONNECT_TIMEOUT</c> / <c>connect_timeout</c>; default 10 s; .NET 8).</summary>
        public TimeSpan ConnectTimeout
        {
            get => _connectTimeout ?? Seconds("CORRA_CONNECT_TIMEOUT", "connect_timeout") ?? TimeSpan.FromSeconds(10);
            set => _connectTimeout = value;
        }

        /// <summary>How long a client assertion lives (default 2 minutes; the server accepts at most 5).</summary>
        public TimeSpan AssertionLifetime { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>A proxy for every call. When not set, <c>HTTPS_PROXY</c> (and <c>NO_PROXY</c>) apply.</summary>
        public IWebProxy? Proxy { get; set; }

        /// <summary>
        /// Your own HTTP handler (for example a test double). It is not disposed. When set, <see cref="Proxy"/>,
        /// <see cref="CaBundle"/> and the client certificate are yours to set on it.
        /// </summary>
        public HttpMessageHandler? HttpMessageHandler { get; set; }

        /// <summary>The logger factory (default <see cref="CorraConfigs.LoggerFactory"/>).</summary>
        public ILoggerFactory? LoggerFactory { get; set; }

        /// <summary>Appended to the User-Agent as <c>app/&lt;value&gt;</c>.</summary>
        public string? UserAgentSuffix { get; set; }

        /// <summary>The profile in effect.</summary>
        public string EffectiveProfile => string.IsNullOrWhiteSpace(Profile) ? CorraProfileStore.DefaultProfileName : Profile!;

        /// <summary>The MCP endpoint in effect, canonical (no trailing slash).</summary>
        /// <exception cref="CorraClientException">Not set anywhere, or not an absolute http(s) URL.</exception>
        public Uri DetermineServiceURL()
        {
            var url = ServiceURL;
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new CorraClientException(
                    "No Warehouse MCP endpoint: set ServiceURL, the CORRA_MCP_WAREHOUSE_URL environment variable, or " +
                    "'mcp_warehouse_url' in ~/.corra/config. It is the workload's Audience on its Identity panel in Corra Data Warehouse.");
            }
            if (!Uri.TryCreate(url!.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
            {
                throw new CorraClientException($"The Warehouse MCP endpoint '{url}' is not an absolute https URL.");
            }
            return new Uri(McpDiscovery.Canonical(uri));
        }

        /// <summary>The client ID in effect.</summary>
        /// <exception cref="CorraClientException">Not set anywhere.</exception>
        public string DetermineClientId()
        {
            var id = ClientId;
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new CorraClientException(
                    "No Warehouse MCP client ID: set ClientId, the CORRA_MCP_WAREHOUSE_CLIENT_ID environment variable, or " +
                    "'mcp_warehouse_client_id' in ~/.corra/config (the workload's Client ID, wid_…).");
            }
            return id!.Trim();
        }

        /// <summary>The signing key in effect, or <c>null</c> when the workload signs in with its client certificate alone.</summary>
        /// <exception cref="CorraClientException">Neither a key nor a certificate is set.</exception>
        public WarehouseMcpSigningKey? DetermineSigningKey()
        {
            if (SigningKey != null) return SigningKey;
            var file = PrivateKeyFile;
            if (!string.IsNullOrWhiteSpace(file)) return WarehouseMcpSigningKey.FromPemFile(file!, SigningAlgorithm);
            if (ClientCertificate != null || !string.IsNullOrWhiteSpace(ClientCertificateFile)) return null;
            throw new CorraClientException(
                "No Warehouse MCP credential: set CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE (or 'mcp_warehouse_private_key_file' in " +
                "~/.corra/config) to the PKCS#8 PEM private key whose public key was registered, or a client certificate " +
                "(CORRA_MCP_WAREHOUSE_CLIENT_CERT_FILE) where the endpoint offers mTLS.");
        }

        /// <summary>The client certificate in effect, or <c>null</c>.</summary>
        public X509Certificate2? DetermineClientCertificate()
        {
            if (ClientCertificate != null) return ClientCertificate;
            var file = ClientCertificateFile;
            if (string.IsNullOrWhiteSpace(file)) return null;
#if NET8_0_OR_GREATER
            try
            {
                var key = ClientCertificateKeyFile;
                using var pem = string.IsNullOrWhiteSpace(key) ? X509Certificate2.CreateFromPemFile(file!) : X509Certificate2.CreateFromPemFile(file!, key);
                // Export and re-import so the key is usable by SslStream on every platform.
                return new X509Certificate2(pem.Export(X509ContentType.Pkcs12));
            }
            catch (Exception e) when (e is System.Security.Cryptography.CryptographicException || e is System.IO.IOException)
            {
                throw new CorraClientException($"The client certificate {file} (with its key) could not be read: {e.Message}", e);
            }
#else
            throw new PlatformNotSupportedException("Reading a PEM client certificate needs .NET 8; set WarehouseMcpConfig.ClientCertificate instead.");
#endif
        }

        private string? Setting(string key) =>
            Env("CORRA_MCP_WAREHOUSE_" + key.ToUpperInvariant()) ?? Profiled("mcp_warehouse_" + key);

        private string? Profiled(string key) => CorraProfileStore.GetConfigValue(EffectiveProfile, key);

        private TimeSpan? Seconds(string env, string key)
        {
            var v = Env(env) ?? Profiled(key);
            if (v == null) return null;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0) return TimeSpan.FromSeconds(s);
            throw new CorraClientException($"{key} must be a number of seconds (got '{v}').");
        }

        private static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v!.Trim();
        }
    }
}

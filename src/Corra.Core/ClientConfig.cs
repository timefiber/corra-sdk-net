using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Logging;

namespace Corra
{
    /// <summary>How the SDK retries.</summary>
    public enum RequestRetryMode
    {
        /// <summary>
        /// Retry throttling (429), 500/502/503/504 and network errors with exponential back-off and
        /// full jitter, honouring <c>Retry-After</c>; never other 4xx. The default (<c>retry_mode = standard</c>).
        /// </summary>
        Standard = 0,

        /// <summary>Never retry (<c>retry_mode = none</c>). The one-time token renewal after <c>TOKEN_EXPIRED</c> still happens.</summary>
        None = 1,
    }

    /// <summary>Process-wide SDK settings, like <c>Amazon.AWSConfigs</c>.</summary>
    public static class CorraConfigs
    {
        /// <summary>
        /// The logger factory every client uses unless its config sets one. The SDK logs under the
        /// <c>Corra</c> category (and <c>Corra.Request</c> per HTTP call at Debug). Secrets are never logged.
        /// </summary>
        public static ILoggerFactory? LoggerFactory { get; set; }

        /// <summary>The default region when neither the config, <c>CORRA_REGION</c> nor <c>~/.corra/config</c> names one.</summary>
        public static string? DefaultRegion { get; set; }
    }

    /// <summary>
    /// Settings shared by every Corra service client, like <c>Amazon.Runtime.ClientConfig</c>. Each service has its own
    /// subclass (for example <c>CorraDataWarehouseConfig</c>). Every setting comes from, in order: what you set in code;
    /// its environment variable (<c>CORRA_REGION</c>, <c>CORRA_MAX_ATTEMPTS</c>, <c>CORRA_RETRY_MODE</c>,
    /// <c>CORRA_CONNECT_TIMEOUT</c>, <c>CORRA_READ_TIMEOUT</c>, <c>CORRA_CA_BUNDLE</c>, <c>CORRA_ENDPOINT_URL_&lt;PRODUCT&gt;</c>,
    /// <c>CORRA_ENDPOINT_URL_ACCOUNT</c>, <c>CORRA_ORGANISATION_ID</c>, <c>CORRA_ENABLE_PLANNED_OPERATIONS</c>); the
    /// product's section of the profile in <c>~/.corra/config</c> (for example <c>datawarehouse =</c> with indented keys);
    /// the profile itself; the default.
    /// </summary>
    public abstract class ClientConfig
    {
        private CorraRegion? _region;
        private int? _maxErrorRetry;
        private RequestRetryMode? _retryMode;
        private TimeSpan? _timeout;
        private TimeSpan? _connectTimeout;
        private bool? _enablePlanned;

        /// <summary>The profile whose <c>~/.corra/config</c> settings apply (default <c>CORRA_PROFILE</c>, else <c>default</c>).</summary>
        public string? Profile { get; set; }

        /// <summary>The region by name (for example <c>ng</c>). Same as setting <see cref="RegionEndpoint"/>.</summary>
        public string? Region
        {
            get => RegionEndpoint?.SystemName;
            set => RegionEndpoint = value == null ? null : CorraRegion.GetByName(value);
        }

        /// <summary>The region set in code. When not set: <c>CORRA_REGION</c>, then <c>region</c> in <c>~/.corra/config</c>.</summary>
        public CorraRegion? RegionEndpoint
        {
            get => _region;
            set => _region = value;
        }

        /// <summary>
        /// An explicit API base URL (a private endpoint or a test server). Else <c>CORRA_ENDPOINT_URL_&lt;PRODUCT&gt;</c>
        /// (for example <c>CORRA_ENDPOINT_URL_DATAWAREHOUSE</c>), <c>CORRA_ENDPOINT_URL</c>, or <c>endpoint_url</c> in the config file.
        /// </summary>
        public string? ServiceURL { get; set; }

        /// <summary>
        /// An explicit Corra account token endpoint. Else <c>CORRA_ENDPOINT_URL_ACCOUNT</c>, or <c>endpoint_url</c> in the
        /// profile's <c>account</c> section, else the region's.
        /// </summary>
        public string? TokenEndpointURL { get; set; }

        /// <summary>How to retry (<c>CORRA_RETRY_MODE</c> / <c>retry_mode</c>: <c>standard</c> or <c>none</c>). Default standard.</summary>
        public RequestRetryMode RetryMode
        {
            get => _retryMode ?? ParseRetryMode(Setting("retry_mode")) ?? RequestRetryMode.Standard;
            set => _retryMode = value;
        }

        /// <summary>Retries after the first attempt: <see cref="MaxAttempts"/> − 1 (default 4).</summary>
        public int MaxErrorRetry
        {
            get => _maxErrorRetry ?? (ParseInt("max_attempts") is int a ? Math.Max(1, a) - 1 : 4);
            set
            {
                if (value < 0 || value > 20) throw new ArgumentOutOfRangeException(nameof(value), "MaxErrorRetry must be 0 to 20.");
                _maxErrorRetry = value;
            }
        }

        /// <summary>Attempts in all, first included (<c>CORRA_MAX_ATTEMPTS</c> / <c>max_attempts</c>; default 5).</summary>
        public int MaxAttempts
        {
            get => MaxErrorRetry + 1;
            set => MaxErrorRetry = value - 1;
        }

        /// <summary>The longest back-off between two attempts (default 20 seconds). <c>Retry-After</c> may ask for more, up to 5 minutes.</summary>
        public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>Each attempt's time limit, request and answer (<c>CORRA_READ_TIMEOUT</c> / <c>read_timeout</c>, seconds; default 60).</summary>
        public TimeSpan Timeout
        {
            get => _timeout ?? ParseSeconds("read_timeout") ?? TimeSpan.FromSeconds(60);
            set => _timeout = value;
        }

        /// <summary>The time limit to open a connection (<c>CORRA_CONNECT_TIMEOUT</c> / <c>connect_timeout</c>; default 10 s; .NET 8 and later).</summary>
        public TimeSpan ConnectTimeout
        {
            get => _connectTimeout ?? ParseSeconds("connect_timeout") ?? TimeSpan.FromSeconds(10);
            set => _connectTimeout = value;
        }

        /// <summary>
        /// A PEM file of extra certificate authorities to trust, for a network that inspects TLS with its own CA
        /// (<c>CORRA_CA_BUNDLE</c> / <c>ca_bundle</c>). Certificates are always checked; the name must always match.
        /// </summary>
        public string? CaBundle
        {
            get => _caBundle ?? Setting("ca_bundle");
            set => _caBundle = value;
        }

        private string? _caBundle;

        /// <summary>
        /// A proxy for every call (the token endpoint's too). When not set, <c>HTTPS_PROXY</c> (and <c>NO_PROXY</c>) apply.
        /// </summary>
        public IWebProxy? Proxy { get; set; }

        /// <summary>
        /// Your own HTTP handler (for example a test double). The client does not dispose it. When set,
        /// <see cref="Proxy"/>, <see cref="CaBundle"/> and <see cref="ConnectTimeout"/> are yours to set on it.
        /// </summary>
        public HttpMessageHandler? HttpMessageHandler { get; set; }

        /// <summary>Appended to the User-Agent as <c>app/&lt;value&gt;</c>.</summary>
        public string? UserAgentSuffix { get; set; }

        /// <summary>The logger factory for this client (default <see cref="CorraConfigs.LoggerFactory"/>).</summary>
        public ILoggerFactory? LoggerFactory { get; set; }

        /// <summary>
        /// The organisation calls act in, for products that take it as a header (Corra DBaaS <c>Corra-Organisation</c>):
        /// <c>CORRA_ORGANISATION_ID</c> / <c>organisation_id</c>. An access-key token already names its organisation.
        /// </summary>
        public string? OrganisationId
        {
            get => _organisationId ?? Setting("organisation_id");
            set => _organisationId = value;
        }

        private string? _organisationId;

        /// <summary>
        /// Call operations the contract marks <c>x-corra-availability: planned</c> instead of refusing them with
        /// <see cref="CorraOperationNotAvailableException"/> (<c>CORRA_ENABLE_PLANNED_OPERATIONS</c> /
        /// <c>enable_planned_operations</c>). For pre-release testing only.
        /// </summary>
        public bool EnablePlannedOperations
        {
            get => _enablePlanned ?? ParseBool(Setting("enable_planned_operations")) ?? false;
            set => _enablePlanned = value;
        }

        /// <summary>The product's name, for example <c>Corra Data Warehouse</c>.</summary>
        public abstract string ServiceName { get; }

        /// <summary>The product's short id, for example <c>datawarehouse</c> (User-Agent, environment variable suffix, config section).</summary>
        public abstract string ServiceId { get; }

        /// <summary>The RFC 8707 resource the access key's token is requested for, for example <c>urn:corra:api:datawarehouse</c>.</summary>
        public abstract string Resource { get; }

        /// <summary>The API base URL template from the contract, with <c>{cell}</c>.</summary>
        public abstract string EndpointTemplate { get; }

        /// <summary>The contract version the client was generated from, for example <c>2026-12-16</c>.</summary>
        public abstract string ApiVersion { get; }

        /// <summary>The profile in effect.</summary>
        public string EffectiveProfile => string.IsNullOrWhiteSpace(Profile) ? CorraProfileStore.DefaultProfileName : Profile!;

        /// <summary>The API base URL the client calls.</summary>
        public Uri DetermineServiceURL()
        {
            var url = ServiceURL
                ?? Env("CORRA_ENDPOINT_URL_" + ServiceId.ToUpperInvariant())
                ?? Env("CORRA_ENDPOINT_URL")
                ?? CorraProfileStore.GetConfigValue(EffectiveProfile, ServiceId + ".endpoint_url")
                ?? CorraProfileStore.GetConfigValue(EffectiveProfile, "endpoint_url");
            if (!string.IsNullOrEmpty(url)) return new Uri(url!.TrimEnd('/'));
            return ResolveRegion().ResolveTemplate(EndpointTemplate);
        }

        /// <summary>The token endpoint the client exchanges its access key at.</summary>
        public Uri DetermineTokenEndpoint()
        {
            var url = TokenEndpointURL
                ?? Env("CORRA_ENDPOINT_URL_ACCOUNT")
                ?? CorraProfileStore.GetConfigValue(EffectiveProfile, "account.endpoint_url");
            if (!string.IsNullOrEmpty(url)) return new Uri(url!);
            return ResolveRegion().TokenEndpoint;
        }

        /// <summary>The region in effect: the config's, else <c>CORRA_REGION</c>, else the profile's.</summary>
        /// <exception cref="CorraClientException">No region anywhere.</exception>
        public CorraRegion ResolveRegion()
        {
            if (RegionEndpoint != null) return RegionEndpoint;
            var region = FallbackRegionFactory.GetRegion(EffectiveProfile);
            if (region != null) return region;
            throw new CorraClientException(
                "No Corra region: set Region on the client config, the CORRA_REGION environment variable, " +
                "or 'region' for your profile in ~/.corra/config (for example 'ng').");
        }

        /// <summary>A setting: <c>CORRA_&lt;KEY&gt;</c>, then the product section of the profile, then the profile.</summary>
        internal string? Setting(string key) =>
            Env("CORRA_" + key.ToUpperInvariant())
            ?? CorraProfileStore.GetConfigValue(EffectiveProfile, ServiceId + "." + key)
            ?? CorraProfileStore.GetConfigValue(EffectiveProfile, key);

        private static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v!.Trim();
        }

        private int? ParseInt(string key)
        {
            var v = Setting(key);
            if (v == null) return null;
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 1 && i <= 21) return i;
            throw new CorraClientException($"{key} must be a whole number from 1 to 21 (got '{v}').");
        }

        private TimeSpan? ParseSeconds(string key)
        {
            var v = Setting(key);
            if (v == null) return null;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0) return TimeSpan.FromSeconds(s);
            throw new CorraClientException($"{key} must be a number of seconds (got '{v}').");
        }

        private static RequestRetryMode? ParseRetryMode(string? v)
        {
            if (v == null) return null;
            switch (v.ToLowerInvariant())
            {
                case "standard":
                case "adaptive":
                case "legacy":
                    return RequestRetryMode.Standard;
                case "none":
                case "off":
                    return RequestRetryMode.None;
                default:
                    throw new CorraClientException($"retry_mode must be standard or none (got '{v}').");
            }
        }

        private static bool? ParseBool(string? v)
        {
            if (v == null) return null;
            switch (v.ToLowerInvariant())
            {
                case "true": case "1": case "yes": return true;
                case "false": case "0": case "no": return false;
                default: throw new CorraClientException($"enable_planned_operations must be true or false (got '{v}').");
            }
        }
    }
}

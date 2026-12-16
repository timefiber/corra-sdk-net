using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Corra.Extensions.NETCore.Setup
{
    /// <summary>
    /// How clients are created from configuration, like <c>Amazon.Extensions.NETCore.Setup.AWSOptions</c>. Read it from
    /// appsettings with <see cref="ConfigurationExtensions.GetCorraOptions(IConfiguration, string)"/>:
    /// <code>
    /// "Corra": {
    ///   "Region": "ng",
    ///   "Profile": "uploads",
    ///   "ProfilesLocation": "/etc/corra/credentials",
    ///   "ServiceURL": null,
    ///   "MaxAttempts": 5,
    ///   "Timeout": "00:01:40"
    /// }
    /// </code>
    /// An access key can also come from configuration (<c>Corra:AccessKeyId</c>, <c>Corra:SecretAccessKey</c>), for
    /// example from Azure Key Vault, AWS Secrets Manager or user secrets; never put the secret in appsettings.json.
    /// </summary>
    public sealed class CorraOptions
    {
        /// <summary>The region, for example <c>ng</c>.</summary>
        public CorraRegion? Region { get; set; }

        /// <summary>A profile in the credentials file.</summary>
        public string? Profile { get; set; }

        /// <summary>The credentials file (default <c>~/.corra/credentials</c>).</summary>
        public string? ProfilesLocation { get; set; }

        /// <summary>Credentials to use as is (they win over everything else).</summary>
        public CorraCredentials? Credentials { get; set; }

        /// <summary>Settings copied onto every client's config: ServiceURL, MaxErrorRetry, Timeout, …</summary>
        public ClientConfigOverrides DefaultClientConfig { get; } = new ClientConfigOverrides();

        /// <summary>
        /// The credential chain with configuration in front: <see cref="Credentials"/>; then the key in configuration;
        /// then <see cref="Profile"/>; then the default chain (environment variables, <c>CORRA_PROFILE</c>, <c>default</c> profile).
        /// </summary>
        public CorraCredentials ResolveCredentials()
        {
            if (Credentials != null) return Credentials;
            if (!string.IsNullOrEmpty(Profile)) return new StoredProfileCorraCredentials(Profile, ProfilesLocation);
            if (!string.IsNullOrEmpty(ProfilesLocation)) return new StoredProfileCorraCredentials(null, ProfilesLocation);
            return FallbackCredentialsFactory.GetCredentials();
        }

        /// <summary>Creates a client for the service interface <typeparamref name="T"/> (for example <c>ICorraDataWarehouse</c>).</summary>
        public T CreateServiceClient<T>(ILoggerFactory? loggerFactory = null) where T : class, IDisposable =>
            (T)CreateServiceClient(typeof(T), loggerFactory);

        internal object CreateServiceClient(Type serviceInterface, ILoggerFactory? loggerFactory)
        {
            // Like the AWS extensions: the concrete client and its config live in the interface's assembly.
            var assembly = serviceInterface.Assembly;
            var clientType = assembly.GetExportedTypes().FirstOrDefault(t =>
                t.IsClass && !t.IsAbstract && serviceInterface.IsAssignableFrom(t) && typeof(CorraServiceClient).IsAssignableFrom(t))
                ?? throw new CorraClientException($"No Corra client implements {serviceInterface.FullName}.");
            var configType = assembly.GetExportedTypes().FirstOrDefault(t => t.IsClass && !t.IsAbstract && typeof(ClientConfig).IsAssignableFrom(t))
                ?? throw new CorraClientException($"No Corra client config in {assembly.GetName().Name}.");
            var config = (ClientConfig)Activator.CreateInstance(configType)!;
            if (Profile != null) config.Profile = Profile;
            if (Region != null) config.RegionEndpoint = Region;
            else if (Profile != null) config.RegionEndpoint = FallbackRegionFactory.GetRegion(Profile);
            DefaultClientConfig.ApplyTo(config);
            if (loggerFactory != null && config.LoggerFactory == null) config.LoggerFactory = loggerFactory;
            var ctor = clientType.GetConstructor(new[] { typeof(CorraCredentials), configType })
                ?? throw new CorraClientException($"{clientType.Name} has no (CorraCredentials, {configType.Name}) constructor.");
            try
            {
                return ctor.Invoke(new object[] { ResolveCredentials(), config });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>Client settings read from configuration and applied to every client.</summary>
    public sealed class ClientConfigOverrides
    {
        /// <summary><see cref="ClientConfig.ServiceURL"/>.</summary>
        public string? ServiceURL { get; set; }

        /// <summary><see cref="ClientConfig.TokenEndpointURL"/>.</summary>
        public string? TokenEndpointURL { get; set; }

        /// <summary><see cref="ClientConfig.MaxErrorRetry"/>.</summary>
        public int? MaxErrorRetry { get; set; }

        /// <summary><see cref="ClientConfig.Timeout"/>.</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary><see cref="ClientConfig.ConnectTimeout"/>.</summary>
        public TimeSpan? ConnectTimeout { get; set; }

        /// <summary><see cref="ClientConfig.RetryMode"/>.</summary>
        public RequestRetryMode? RetryMode { get; set; }

        /// <summary><see cref="ClientConfig.UserAgentSuffix"/>.</summary>
        public string? UserAgentSuffix { get; set; }

        /// <summary><see cref="ClientConfig.CaBundle"/>.</summary>
        public string? CaBundle { get; set; }

        /// <summary><see cref="ClientConfig.OrganisationId"/>.</summary>
        public string? OrganisationId { get; set; }

        /// <summary><see cref="ClientConfig.EnablePlannedOperations"/>.</summary>
        public bool? EnablePlannedOperations { get; set; }

        internal void ApplyTo(ClientConfig config)
        {
            if (ServiceURL != null) config.ServiceURL = ServiceURL;
            if (TokenEndpointURL != null) config.TokenEndpointURL = TokenEndpointURL;
            if (MaxErrorRetry.HasValue) config.MaxErrorRetry = MaxErrorRetry.Value;
            if (Timeout.HasValue) config.Timeout = Timeout.Value;
            if (ConnectTimeout.HasValue) config.ConnectTimeout = ConnectTimeout.Value;
            if (RetryMode.HasValue) config.RetryMode = RetryMode.Value;
            if (UserAgentSuffix != null) config.UserAgentSuffix = UserAgentSuffix;
            if (CaBundle != null) config.CaBundle = CaBundle;
            if (OrganisationId != null) config.OrganisationId = OrganisationId;
            if (EnablePlannedOperations.HasValue) config.EnablePlannedOperations = EnablePlannedOperations.Value;
        }
    }

    /// <summary>Reads <see cref="CorraOptions"/> from <see cref="IConfiguration"/>.</summary>
    public static class ConfigurationExtensions
    {
        /// <summary>The <c>Corra</c> section (or <paramref name="sectionName"/>) as options.</summary>
        /// <exception cref="CorraClientException">A value is not valid (the message names it; secrets are never shown).</exception>
        public static CorraOptions GetCorraOptions(this IConfiguration configuration, string sectionName = "Corra")
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            var s = configuration.GetSection(sectionName);
            var o = new CorraOptions();
            if (!string.IsNullOrWhiteSpace(s["Region"])) o.Region = CorraRegion.GetByName(s["Region"]!);
            o.Profile = Blank(s["Profile"]);
            o.ProfilesLocation = Blank(s["ProfilesLocation"]);
            var id = Blank(s["AccessKeyId"]);
            var secret = Blank(s["SecretAccessKey"]);
            if (id != null || secret != null)
            {
                if (id == null || secret == null) throw new CorraClientException($"{sectionName}:AccessKeyId and {sectionName}:SecretAccessKey must both be set.");
                o.Credentials = new BasicCorraCredentials(id, secret);
            }
            var c = o.DefaultClientConfig;
            c.ServiceURL = Blank(s["ServiceURL"]);
            c.TokenEndpointURL = Blank(s["TokenEndpointURL"]);
            c.UserAgentSuffix = Blank(s["UserAgentSuffix"]);
            c.MaxErrorRetry = Int(s, sectionName, "MaxErrorRetry");
            var attempts = Int(s, sectionName, "MaxAttempts");
            if (attempts.HasValue) c.MaxErrorRetry = Math.Max(1, attempts.Value) - 1;
            c.CaBundle = Blank(s["CaBundle"]);
            c.OrganisationId = Blank(s["OrganisationId"]);
            var planned = Blank(s["EnablePlannedOperations"]);
            if (planned != null)
            {
                if (!bool.TryParse(planned, out var p)) throw new CorraClientException($"{sectionName}:EnablePlannedOperations must be true or false.");
                c.EnablePlannedOperations = p;
            }
            c.Timeout = Time(s, sectionName, "Timeout");
            c.ConnectTimeout = Time(s, sectionName, "ConnectTimeout");
            var mode = Blank(s["RetryMode"]);
            if (mode != null)
            {
                if (!Enum.TryParse<RequestRetryMode>(mode, true, out var m)) throw new CorraClientException($"{sectionName}:RetryMode must be Standard or None.");
                c.RetryMode = m;
            }
            return o;
        }

        private static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v!.Trim();

        private static int? Int(IConfigurationSection s, string section, string key)
        {
            var v = Blank(s[key]);
            if (v == null) return null;
            if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) throw new CorraClientException($"{section}:{key} must be a whole number.");
            return i;
        }

        private static TimeSpan? Time(IConfigurationSection s, string section, string key)
        {
            var v = Blank(s[key]);
            if (v == null) return null;
            if (TimeSpan.TryParse(v, CultureInfo.InvariantCulture, out var t)) return t;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs)) return TimeSpan.FromSeconds(secs);
            throw new CorraClientException($"{section}:{key} must be a time span (hh:mm:ss) or seconds.");
        }
    }

    /// <summary>Registers Corra clients with dependency injection, like <c>AddAWSService&lt;T&gt;()</c>.</summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>Sets the options every <see cref="AddCorraService{T}"/> client is created with.</summary>
        public static IServiceCollection AddDefaultCorraOptions(this IServiceCollection services, CorraOptions options)
        {
            services.Replace(ServiceDescriptor.Singleton(options));
            return services;
        }

        /// <summary>
        /// Registers the client for <typeparamref name="T"/> (for example <c>ICorraDataWarehouse</c>), a singleton by
        /// default: clients are thread-safe and hold the cached token and HTTP connections. Uses
        /// <paramref name="options"/>, else the registered <see cref="CorraOptions"/>, else the
        /// <c>Corra</c> section of the registered <see cref="IConfiguration"/>, else the default chains.
        /// </summary>
        public static IServiceCollection AddCorraService<T>(this IServiceCollection services, CorraOptions? options = null,
            ServiceLifetime lifetime = ServiceLifetime.Singleton) where T : class, IDisposable
        {
            services.TryAdd(new ServiceDescriptor(typeof(T), sp =>
            {
                var o = options ?? sp.GetService<CorraOptions>() ?? sp.GetService<IConfiguration>()?.GetCorraOptions() ?? new CorraOptions();
                return o.CreateServiceClient(typeof(T), sp.GetService<ILoggerFactory>());
            }, lifetime));
            return services;
        }
    }
}

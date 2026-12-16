using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Corra
{
    /// <summary>
    /// A Corra account access key: its ID (<c>CAK…</c>, 20 characters) and secret (40 characters).
    /// <see cref="ToString"/> never shows the secret.
    /// </summary>
    public sealed class ImmutableCredentials
    {
        /// <summary>Creates the key pair.</summary>
        /// <exception cref="ArgumentException">Either part is empty.</exception>
        public ImmutableCredentials(string accessKeyId, string secretAccessKey)
        {
            if (string.IsNullOrWhiteSpace(accessKeyId)) throw new ArgumentException("The access key ID is empty.", nameof(accessKeyId));
            if (string.IsNullOrWhiteSpace(secretAccessKey)) throw new ArgumentException("The secret access key is empty.", nameof(secretAccessKey));
            AccessKeyId = accessKeyId.Trim();
            SecretAccessKey = secretAccessKey.Trim();
        }

        /// <summary>The access key ID, for example <c>CAKQ2D7N4V6X2Z3B5C7H</c>. Not a secret.</summary>
        public string AccessKeyId { get; }

        /// <summary>The secret access key. Never log it.</summary>
        public string SecretAccessKey { get; }

        /// <inheritdoc />
        public override string ToString() => $"{AccessKeyId} (secret hidden)";
    }

    /// <summary>Where a client gets its access key from, like <c>Amazon.Runtime.AWSCredentials</c>.</summary>
    public abstract class CorraCredentials
    {
        /// <summary>The access key.</summary>
        /// <exception cref="CorraClientException">The source has no usable key.</exception>
        public abstract ImmutableCredentials GetCredentials();

        /// <summary>The access key, asynchronously (override for sources that read a vault).</summary>
        public virtual Task<ImmutableCredentials> GetCredentialsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(GetCredentials());
    }

    /// <summary>An access key given in code (load it from a secret store, never a source file).</summary>
    public sealed class BasicCorraCredentials : CorraCredentials
    {
        private readonly ImmutableCredentials _credentials;

        /// <summary>Creates the credentials.</summary>
        public BasicCorraCredentials(string accessKeyId, string secretAccessKey)
        {
            _credentials = new ImmutableCredentials(accessKeyId, secretAccessKey);
        }

        /// <inheritdoc />
        public override ImmutableCredentials GetCredentials() => _credentials;

        /// <inheritdoc />
        public override string ToString() => $"BasicCorraCredentials({_credentials})";
    }

    /// <summary>The access key in <c>CORRA_ACCESS_KEY_ID</c> and <c>CORRA_SECRET_ACCESS_KEY</c>.</summary>
    public sealed class EnvironmentVariablesCorraCredentials : CorraCredentials
    {
        /// <summary>The access key ID variable.</summary>
        public const string AccessKeyIdVariable = "CORRA_ACCESS_KEY_ID";

        /// <summary>The secret variable.</summary>
        public const string SecretAccessKeyVariable = "CORRA_SECRET_ACCESS_KEY";

        /// <summary>Whether both variables are set.</summary>
        public static bool IsSet =>
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AccessKeyIdVariable)) &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SecretAccessKeyVariable));

        /// <inheritdoc />
        public override ImmutableCredentials GetCredentials()
        {
            var id = Environment.GetEnvironmentVariable(AccessKeyIdVariable);
            var secret = Environment.GetEnvironmentVariable(SecretAccessKeyVariable);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
            {
                throw new CorraClientException($"{AccessKeyIdVariable} and {SecretAccessKeyVariable} must both be set.");
            }
            return new ImmutableCredentials(id!, secret!);
        }
    }

    /// <summary>
    /// A profile in the shared credentials file <c>~/.corra/credentials</c> (INI; keys
    /// <c>corra_access_key_id</c>, <c>corra_secret_access_key</c>). The profile is the one named, else
    /// <c>CORRA_PROFILE</c>, else <c>default</c>; the file is the one named, else
    /// <c>CORRA_SHARED_CREDENTIALS_FILE</c>, else <c>~/.corra/credentials</c>.
    /// </summary>
    public sealed class StoredProfileCorraCredentials : CorraCredentials
    {
        /// <summary>Uses the profile and file named (or the defaults).</summary>
        public StoredProfileCorraCredentials(string? profileName = null, string? credentialsFilePath = null)
        {
            ProfileName = profileName ?? CorraProfileStore.DefaultProfileName;
            CredentialsFilePath = credentialsFilePath ?? CorraProfileStore.DefaultCredentialsFilePath;
        }

        /// <summary>The profile read.</summary>
        public string ProfileName { get; }

        /// <summary>The credentials file read.</summary>
        public string CredentialsFilePath { get; }

        /// <inheritdoc />
        public override ImmutableCredentials GetCredentials()
        {
            var sections = CorraProfileStore.ReadIni(CredentialsFilePath);
            if (sections == null) throw new CorraClientException($"The credentials file {CredentialsFilePath} does not exist.");
            if (!sections.TryGetValue(ProfileName, out var profile))
            {
                throw new CorraClientException($"Profile '{ProfileName}' is not in {CredentialsFilePath}.");
            }
            profile.TryGetValue("corra_access_key_id", out var id);
            profile.TryGetValue("corra_secret_access_key", out var secret);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
            {
                throw new CorraClientException(
                    $"Profile '{ProfileName}' in {CredentialsFilePath} needs corra_access_key_id and corra_secret_access_key.");
            }
            return new ImmutableCredentials(id!, secret!);
        }

        /// <inheritdoc />
        public override string ToString() => $"StoredProfileCorraCredentials({ProfileName})";
    }

    /// <summary>Reads <c>~/.corra/credentials</c> and <c>~/.corra/config</c>.</summary>
    public static class CorraProfileStore
    {
        /// <summary>The profile in effect: <c>CORRA_PROFILE</c>, else <c>default</c>.</summary>
        public static string DefaultProfileName
        {
            get
            {
                var p = Environment.GetEnvironmentVariable("CORRA_PROFILE");
                return string.IsNullOrWhiteSpace(p) ? "default" : p!.Trim();
            }
        }

        /// <summary><c>CORRA_SHARED_CREDENTIALS_FILE</c>, else <c>~/.corra/credentials</c>.</summary>
        public static string DefaultCredentialsFilePath =>
            Env("CORRA_SHARED_CREDENTIALS_FILE") ?? Path.Combine(HomeDirectory, ".corra", "credentials");

        /// <summary><c>CORRA_CONFIG_FILE</c>, else <c>~/.corra/config</c>.</summary>
        public static string DefaultConfigFilePath =>
            Env("CORRA_CONFIG_FILE") ?? Path.Combine(HomeDirectory, ".corra", "config");

        /// <summary>Whether the credentials file has this profile.</summary>
        public static bool HasProfile(string profileName, string? credentialsFilePath = null)
        {
            var sections = ReadIni(credentialsFilePath ?? DefaultCredentialsFilePath);
            return sections != null && sections.ContainsKey(profileName);
        }

        /// <summary>
        /// A setting of a profile in the config file (<c>[default]</c> or <c>[profile name]</c>). A product's own settings
        /// are read as <c>product.key</c> (for example <c>datawarehouse.max_attempts</c>).
        /// </summary>
        public static string? GetConfigValue(string profileName, string key, string? configFilePath = null)
        {
            var sections = ReadIni(configFilePath ?? DefaultConfigFilePath);
            if (sections == null) return null;
            var name = profileName == "default" ? "default" : "profile " + profileName;
            if (sections.TryGetValue(name, out var s) && s.TryGetValue(key, out var v)) return v;
            // Tolerate "[name]" without the "profile " prefix, as the credentials file writes it.
            if (sections.TryGetValue(profileName, out s) && s.TryGetValue(key, out v)) return v;
            return null;
        }

        internal static string HomeDirectory =>
            Env("CORRA_HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>Parses an INI file; <c>null</c> when it does not exist. Section and key names are case-sensitive.</summary>
        internal static Dictionary<string, Dictionary<string, string>>? ReadIni(string path)
        {
            if (!File.Exists(path)) return null;
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            Dictionary<string, string>? current = null;
            string? parent = null; // a "product =" key whose settings follow, indented
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                var indented = raw.Length > 0 && char.IsWhiteSpace(raw[0]);
                if (indented && parent != null && current != null)
                {
                    var e = line.IndexOf('=');
                    if (e > 0) current[parent + "." + line.Substring(0, e).Trim()] = line.Substring(e + 1).Trim();
                    continue;
                }
                parent = null;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    var name = line.Substring(1, line.Length - 2).Trim();
                    if (!result.TryGetValue(name, out current))
                    {
                        current = new Dictionary<string, string>(StringComparer.Ordinal);
                        result[name] = current;
                    }
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq <= 0 || current == null) continue;
                var key = line.Substring(0, eq).Trim();
                var value = line.Substring(eq + 1).Trim();
                if (value.Length == 0) parent = key; // nested section, e.g. "datawarehouse ="
                else current[key] = value;
            }
            return result;
        }

        private static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v;
        }
    }

    /// <summary>
    /// The default credential chain, like <c>Amazon.Runtime.FallbackCredentialsFactory</c>:
    /// <list type="number">
    /// <item><description><c>CORRA_ACCESS_KEY_ID</c> + <c>CORRA_SECRET_ACCESS_KEY</c>;</description></item>
    /// <item><description>the profile <c>CORRA_PROFILE</c> (else <c>default</c>) in <c>~/.corra/credentials</c>.</description></item>
    /// </list>
    /// The Corra.Extensions.NETCore.Setup package puts appsettings (<c>Corra:Profile</c>, or a key from a secret store) in front.
    /// </summary>
    public static class FallbackCredentialsFactory
    {
        /// <summary>The first source in the chain that has an access key.</summary>
        /// <exception cref="CorraClientException">No source has one.</exception>
        public static CorraCredentials GetCredentials()
        {
            if (EnvironmentVariablesCorraCredentials.IsSet) return new EnvironmentVariablesCorraCredentials();
            var profile = CorraProfileStore.DefaultProfileName;
            var file = CorraProfileStore.DefaultCredentialsFilePath;
            if (CorraProfileStore.HasProfile(profile, file)) return new StoredProfileCorraCredentials(profile, file);
            throw new CorraClientException(
                "No Corra access key found. Tried: the CORRA_ACCESS_KEY_ID and CORRA_SECRET_ACCESS_KEY environment variables; " +
                $"profile '{profile}' in {file}. Create an access key in Corra home (Organisation > Access keys).");
        }
    }

    /// <summary>The default region chain: <c>CORRA_REGION</c>, then the profile's <c>region</c> in <c>~/.corra/config</c>, then <see cref="CorraConfigs.DefaultRegion"/>.</summary>
    public static class FallbackRegionFactory
    {
        /// <summary>The region, or <c>null</c> when none is configured.</summary>
        public static CorraRegion? GetRegion(string? profileName = null)
        {
            var env = Environment.GetEnvironmentVariable("CORRA_REGION");
            if (!string.IsNullOrWhiteSpace(env)) return CorraRegion.GetByName(env!);
            var fromConfig = CorraProfileStore.GetConfigValue(profileName ?? CorraProfileStore.DefaultProfileName, "region");
            if (!string.IsNullOrWhiteSpace(fromConfig)) return CorraRegion.GetByName(fromConfig!);
            return CorraConfigs.DefaultRegion == null ? null : CorraRegion.GetByName(CorraConfigs.DefaultRegion);
        }
    }
}

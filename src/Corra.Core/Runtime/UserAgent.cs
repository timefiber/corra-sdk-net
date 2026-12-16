using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Corra
{
    /// <summary>Builds the SDK's User-Agent, like the AWS SDKs': <c>corra-sdk-net/1.0.0 os/… lang/.NET#… api/datawarehouse#2026-12-16 app/…</c>.</summary>
    public static class UserAgent
    {
        /// <summary>The SDK version (the Corra.Core package version).</summary>
        public static string SdkVersion { get; } = ReadVersion();

        /// <summary>The User-Agent for a service client.</summary>
        public static string Build(string serviceId, string apiVersion, string? suffix)
        {
            var sb = new StringBuilder();
            sb.Append("corra-sdk-net/").Append(SdkVersion);
            sb.Append(" os/").Append(Token(OsName())).Append('#').Append(Token(Environment.OSVersion.Version.ToString()));
            sb.Append(" lang/.NET#").Append(Token(Environment.Version.ToString()));
            sb.Append(" md/").Append(Token(RuntimeInformation.FrameworkDescription));
            sb.Append(" api/").Append(Token(serviceId)).Append('#').Append(Token(apiVersion));
            if (!string.IsNullOrWhiteSpace(suffix)) sb.Append(" app/").Append(Token(suffix!));
            return sb.ToString();
        }

        private static string OsName()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "windows";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "macos";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "linux";
            return "other";
        }

        // RFC 9110 token characters only.
        private static string Token(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                sb.Append(char.IsLetterOrDigit(c) && c < 128 || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0 ? c : '_');
            }
            return sb.ToString();
        }

        private static string ReadVersion()
        {
            var info = typeof(UserAgent).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrEmpty(info)) return "0.0.0";
            var plus = info!.IndexOf('+');
            return plus > 0 ? info.Substring(0, plus) : info;
        }
    }
}

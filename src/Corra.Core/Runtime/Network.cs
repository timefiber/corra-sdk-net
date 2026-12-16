using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Corra
{
    /// <summary><c>HTTPS_PROXY</c> (or <c>https_proxy</c>) with <c>NO_PROXY</c> exclusions, on every platform and runtime.</summary>
    internal sealed class EnvironmentProxy : IWebProxy
    {
        private readonly Uri _proxy;
        private readonly string[] _noProxy;

        internal EnvironmentProxy(Uri proxy, string? noProxy)
        {
            _proxy = proxy;
            _noProxy = (noProxy ?? string.Empty).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(h => h.Trim().ToLowerInvariant()).ToArray();
            var userInfo = proxy.UserInfo;
            if (!string.IsNullOrEmpty(userInfo))
            {
                var parts = Uri.UnescapeDataString(userInfo).Split(new[] { ':' }, 2);
                Credentials = new NetworkCredential(parts[0], parts.Length > 1 ? parts[1] : string.Empty);
            }
        }

        public ICredentials? Credentials { get; set; }

        /// <summary>The proxy the environment names, or <c>null</c>.</summary>
        public static IWebProxy? FromEnvironment()
        {
            var url = Get("HTTPS_PROXY") ?? Get("https_proxy");
            if (url == null) return null;
            if (!url.Contains("://")) url = "http://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                throw new CorraClientException("HTTPS_PROXY is not a valid URL.");
            }
            return new EnvironmentProxy(uri, Get("NO_PROXY") ?? Get("no_proxy"));
        }

        public Uri GetProxy(Uri destination) => IsBypassed(destination) ? destination : _proxy;

        public bool IsBypassed(Uri host)
        {
            var h = host.Host.ToLowerInvariant();
            foreach (var rule in _noProxy)
            {
                if (rule == "*") return true;
                var r = rule.TrimStart('*');
                var colon = r.LastIndexOf(':');
                if (colon > 0 && r.IndexOf(']') < colon) r = r.Substring(0, colon); // drop a port
                if (r.StartsWith(".")) { if (h.EndsWith(r) || h == r.Substring(1)) return true; }
                else if (h == r || h.EndsWith("." + r)) return true;
            }
            return false;
        }

        private static string? Get(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v!.Trim();
        }
    }

    /// <summary>
    /// Trusts the certificate authorities in a PEM bundle as well as the system's. The host name must still match and
    /// the chain must still be valid apart from its root being one of the bundle's.
    /// </summary>
    internal sealed class CaBundleTrust
    {
        private static readonly Regex Pem = new Regex("-----BEGIN CERTIFICATE-----([A-Za-z0-9+/=\\s]+)-----END CERTIFICATE-----", RegexOptions.CultureInvariant);
        private readonly List<X509Certificate2> _roots;

        public CaBundleTrust(string path)
        {
            if (!File.Exists(path)) throw new CorraClientException($"The CA bundle {path} does not exist.");
            _roots = Pem.Matches(File.ReadAllText(path)).Cast<Match>()
                .Select(m => new X509Certificate2(Convert.FromBase64String(Regex.Replace(m.Groups[1].Value, "\\s", string.Empty))))
                .ToList();
            if (_roots.Count == 0) throw new CorraClientException($"The CA bundle {path} holds no PEM certificate.");
        }

        internal IReadOnlyList<X509Certificate2> Roots => _roots;

        public bool Validate(X509Certificate? certificate, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (certificate == null || errors != SslPolicyErrors.RemoteCertificateChainErrors) return false; // name mismatch: never
            using var leaf = new X509Certificate2(certificate);
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
            foreach (var root in _roots) chain.ChainPolicy.ExtraStore.Add(root);
            if (!chain.Build(leaf)) return false;
            // Every status but "untrusted root" must be clear, and the root must be one of the bundle's.
            foreach (var element in chain.ChainElements)
            {
                foreach (var status in element.ChainElementStatus)
                {
                    if (status.Status != X509ChainStatusFlags.UntrustedRoot && status.Status != X509ChainStatusFlags.NoError) return false;
                }
            }
            var top = chain.ChainElements[chain.ChainElements.Count - 1].Certificate;
            return _roots.Any(r => string.Equals(r.Thumbprint, top.Thumbprint, StringComparison.OrdinalIgnoreCase));
        }
    }
}

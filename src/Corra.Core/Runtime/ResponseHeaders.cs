using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Corra.Internal
{
    /// <summary>Reads the headers every Corra answer may carry into <see cref="ResponseMetadata"/>. Absent or malformed: <c>null</c>.</summary>
    internal static class ResponseHeaders
    {
        public static ResponseMetadata Read(HttpResponseMessage response, int attempts)
        {
            return new ResponseMetadata
            {
                RequestId = First(response, "X-Request-Id") ?? First(response, "Corra-Request-Id"),
                HttpStatusCode = (int)response.StatusCode,
                Attempts = attempts,
                IdempotencyReplayed = IsTrue(First(response, "Idempotency-Replayed")) || IsTrue(First(response, "Idempotent-Replayed")),
                RateLimit = ParseRateLimit(First(response, "RateLimit-Policy"), First(response, "RateLimit")),
                Deprecation = ParseDeprecation(First(response, "Deprecation"), First(response, "Sunset"), All(response, "Link")),
            };
        }

        public static string? First(HttpResponseMessage response, string name)
        {
            var v = All(response, name);
            return v.Count == 0 ? null : string.Join(",", v);
        }

        private static List<string> All(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out var values)) return values.ToList();
            if (response.Content != null && response.Content.Headers.TryGetValues(name, out values)) return values.ToList();
            return new List<string>();
        }

        private static bool IsTrue(string? v) => string.Equals(v?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// <c>RateLimit-Policy: "access-key";q=100;w=60</c> and <c>RateLimit: "access-key";r=97;t=42</c> (the first
        /// policy when several are listed). <c>null</c> when neither header is there.
        /// </summary>
        public static RateLimitInfo? ParseRateLimit(string? policyHeader, string? rateLimitHeader)
        {
            if (string.IsNullOrWhiteSpace(policyHeader) && string.IsNullOrWhiteSpace(rateLimitHeader)) return null;
            var info = new RateLimitInfo();
            var policy = FirstItem(policyHeader);
            if (policy != null)
            {
                info.Policy = policy.Value.Name;
                info.Limit = Number(policy.Value.Params, "q");
                info.WindowSeconds = Number(policy.Value.Params, "w");
            }
            var state = FirstItem(rateLimitHeader);
            if (state != null)
            {
                info.Policy ??= state.Value.Name;
                info.Remaining = Number(state.Value.Params, "r");
                info.ResetSeconds = Number(state.Value.Params, "t");
            }
            return info;
        }

        /// <summary>One structured-field list item: <c>"name";k=v;k2=v2</c> or <c>name;k=v</c>.</summary>
        private static (string? Name, Dictionary<string, string> Params)? FirstItem(string? header)
        {
            if (string.IsNullOrWhiteSpace(header)) return null;
            var item = SplitOutsideQuotes(header!, ',').FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(item)) return null;
            var parts = SplitOutsideQuotes(item!, ';').Select(p => p.Trim()).ToList();
            var named = !parts[0].Contains("=");
            var name = named ? parts[0].Trim('"') : null;
            var ps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts.Skip(named ? 1 : 0))
            {
                var eq = p.IndexOf('=');
                if (eq > 0) ps[p.Substring(0, eq).Trim()] = p.Substring(eq + 1).Trim().Trim('"');
            }
            return (string.IsNullOrEmpty(name) ? null : name, ps);
        }

        private static IEnumerable<string> SplitOutsideQuotes(string s, char sep)
        {
            var inQuotes = false;
            var start = 0;
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '"') inQuotes = !inQuotes;
                else if (s[i] == sep && !inQuotes)
                {
                    yield return s.Substring(start, i - start);
                    start = i + 1;
                }
            }
            yield return s.Substring(start);
        }

        private static long? Number(Dictionary<string, string> ps, string key) =>
            ps.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : (long?)null;

        private static readonly Regex LinkPart = new Regex(@"<(?<url>[^>]*)>\s*(?<params>(?:;\s*[^,;]+)*)", RegexOptions.Compiled);

        /// <summary>The deprecation signals, or <c>null</c> when the answer has none of them.</summary>
        public static DeprecationInfo? ParseDeprecation(string? deprecation, string? sunset, IReadOnlyList<string> links)
        {
            string? link = null;
            foreach (var header in links)
            {
                foreach (Match m in LinkPart.Matches(header))
                {
                    var ps = m.Groups["params"].Value;
                    if (Regex.IsMatch(ps, @";\s*rel\s*=\s*""?(?:[^""]*\s)?deprecation(?:\s[^""]*)?""?", RegexOptions.IgnoreCase))
                    {
                        link = m.Groups["url"].Value;
                        break;
                    }
                }
                if (link != null) break;
            }
            deprecation = string.IsNullOrWhiteSpace(deprecation) ? null : deprecation!.Trim();
            sunset = string.IsNullOrWhiteSpace(sunset) ? null : sunset!.Trim();
            if (deprecation == null && sunset == null && link == null) return null;
            if (string.Equals(deprecation, "false", StringComparison.OrdinalIgnoreCase) && sunset == null && link == null) return null;
            return new DeprecationInfo { Deprecation = deprecation, Sunset = sunset, Link = link };
        }
    }
}

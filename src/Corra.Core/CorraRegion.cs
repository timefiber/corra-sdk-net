using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Corra
{
    /// <summary>
    /// A Corra region (a Corra "cell"): where your organisation's Corra account, Corra Intelligence,
    /// Corra Data Warehouse and Corra DBaaS run. <c>ng</c> is Nigeria (production; Corra Data Warehouse
    /// and Corra DBaaS data in AWS Lagos Local Zone).
    /// </summary>
    /// <remarks>Like <c>Amazon.RegionEndpoint</c>. Use <see cref="GetByName"/> for a region read from configuration.</remarks>
    public sealed class CorraRegion : IEquatable<CorraRegion>
    {
        private static readonly Regex NamePattern = new Regex("^[a-z][a-z0-9-]{0,30}$", RegexOptions.CultureInvariant);
        private static readonly Dictionary<string, CorraRegion> Known = new Dictionary<string, CorraRegion>(StringComparer.Ordinal);

        /// <summary>Nigeria (production).</summary>
        public static readonly CorraRegion NG = Register("ng", "Nigeria");

        /// <summary>Timefiber's staging cell (not for customer data).</summary>
        public static readonly CorraRegion STG = Register("stg", "Staging");

        /// <summary>Timefiber's development cell (not for customer data).</summary>
        public static readonly CorraRegion DEV = Register("dev", "Development");

        private CorraRegion(string systemName, string displayName)
        {
            SystemName = systemName;
            DisplayName = displayName;
        }

        /// <summary>The region's name, for example <c>ng</c>.</summary>
        public string SystemName { get; }

        /// <summary>A readable name, for example <c>Nigeria</c>.</summary>
        public string DisplayName { get; }

        /// <summary>Every region this version of the SDK knows.</summary>
        public static IEnumerable<CorraRegion> EnumerableAllRegions => Known.Values.ToList();

        /// <summary>
        /// The region with this name. A name this SDK version does not know is accepted when it is a
        /// well-formed cell name, so a new Corra cell needs no SDK upgrade.
        /// </summary>
        /// <exception cref="ArgumentException">The name is empty or not a cell name.</exception>
        public static CorraRegion GetByName(string systemName)
        {
            if (systemName == null) throw new ArgumentNullException(nameof(systemName));
            var name = systemName.Trim().ToLowerInvariant();
            lock (Known)
            {
                if (Known.TryGetValue(name, out var region)) return region;
                if (!NamePattern.IsMatch(name))
                {
                    throw new ArgumentException($"'{systemName}' is not a Corra region name (for example 'ng').", nameof(systemName));
                }
                return new CorraRegion(name, name);
            }
        }

        /// <summary>The Corra account token endpoint of this region: <c>https://{cell}-id.corra.timefiber.co/oauth2/token</c>.</summary>
        public Uri TokenEndpoint => new Uri($"https://{SystemName}-id.corra.timefiber.co/oauth2/token");

        /// <summary>Fills a contract URL template's <c>{cell}</c> with this region.</summary>
        public Uri ResolveTemplate(string template) => new Uri(template.Replace("{cell}", SystemName));

        private static CorraRegion Register(string name, string display)
        {
            var region = new CorraRegion(name, display);
            Known[name] = region;
            return region;
        }

        /// <inheritdoc />
        public bool Equals(CorraRegion? other) => other != null && other.SystemName == SystemName;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as CorraRegion);

        /// <inheritdoc />
        public override int GetHashCode() => SystemName.GetHashCode();

        /// <inheritdoc />
        public override string ToString() => $"{DisplayName} ({SystemName})";
    }
}

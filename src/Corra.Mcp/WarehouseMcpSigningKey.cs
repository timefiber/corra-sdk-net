using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corra.Mcp
{
    /// <summary>
    /// The workload's private key that signs its <c>private_key_jwt</c> client assertions (RFC 7523 §2.2): P-256 with
    /// <c>ES256</c>, or RSA of at least 2048 bits with <c>RS256</c> or <c>PS256</c>. The SDK for .NET does not sign with
    /// Ed25519 (the .NET base library has no Ed25519): register a P-256 or RSA key for a .NET workload.
    /// </summary>
    public sealed class WarehouseMcpSigningKey : IDisposable
    {
        private readonly ECDsa? _ec;
        private readonly RSA? _rsa;
        private readonly bool _owned;

        private WarehouseMcpSigningKey(ECDsa? ec, RSA? rsa, string algorithm, bool owned)
        {
            _ec = ec;
            _rsa = rsa;
            Algorithm = algorithm;
            _owned = owned;
        }

        /// <summary>The assertion's <c>alg</c>: <c>ES256</c>, <c>RS256</c> or <c>PS256</c>.</summary>
        public string Algorithm { get; }

        /// <summary>A key in code (from a key vault, for example): a P-256 <see cref="ECDsa"/> or an <see cref="RSA"/> key of at least 2048 bits.</summary>
        /// <param name="key">The private key. The SDK does not dispose it.</param>
        /// <param name="algorithm">The <c>alg</c>; default <c>ES256</c> for P-256 and <c>RS256</c> for RSA.</param>
        public static WarehouseMcpSigningKey FromKey(AsymmetricAlgorithm key, string? algorithm = null) => Wrap(key, algorithm, owned: false);

        private static WarehouseMcpSigningKey Wrap(AsymmetricAlgorithm key, string? algorithm, bool owned)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            var alg = Normalise(algorithm);
            switch (key)
            {
                case ECDsa ec:
                    if (ec.KeySize != 256) throw new CorraClientException($"The Warehouse MCP accepts P-256 EC keys only (this key has {ec.KeySize} bits).");
                    alg ??= "ES256";
                    if (alg != "ES256") throw new CorraClientException($"A P-256 key signs with ES256, not {alg}.");
                    return new WarehouseMcpSigningKey(ec, null, alg, owned);
                case RSA rsa:
                    if (rsa.KeySize < 2048) throw new CorraClientException($"The Warehouse MCP accepts RSA keys of at least 2048 bits (this key has {rsa.KeySize}).");
                    alg ??= "RS256";
                    if (alg != "RS256" && alg != "PS256") throw new CorraClientException($"An RSA key signs with RS256 or PS256, not {alg}.");
                    return new WarehouseMcpSigningKey(null, rsa, alg, owned);
                default:
                    throw new CorraClientException($"A {key.GetType().Name} key cannot sign Warehouse MCP assertions: use a P-256 ECDsa or an RSA key.");
            }
        }

        /// <summary>Reads a PKCS#8 PEM private key file (<c>-----BEGIN PRIVATE KEY-----</c>). Needs .NET 8.</summary>
        public static WarehouseMcpSigningKey FromPemFile(string path, string? algorithm = null)
        {
            if (!File.Exists(path)) throw new CorraClientException($"The Warehouse MCP private key file {path} does not exist.");
            return FromPem(File.ReadAllText(path), algorithm);
        }

        /// <summary>Reads a PKCS#8 PEM private key. Needs .NET 8; on .NET Standard 2.0 use <see cref="FromKey"/>.</summary>
        public static WarehouseMcpSigningKey FromPem(string pem, string? algorithm = null)
        {
            if (pem == null) throw new ArgumentNullException(nameof(pem));
            var alg = Normalise(algorithm);
            if (alg == "EdDSA") throw Ed25519NotSupported();
            if (pem.Contains("ENCRYPTED PRIVATE KEY")) throw new CorraClientException("The Warehouse MCP private key is encrypted: give the SDK an unencrypted PKCS#8 PEM key (keep it in a secret store).");
            if (IsEd25519(pem)) throw Ed25519NotSupported();
#if NET8_0_OR_GREATER
            var ec = ECDsa.Create();
            try
            {
                ec.ImportFromPem(pem);
                return Wrap(ec, alg, owned: true);
            }
            catch (CryptographicException)
            {
                ec.Dispose();
            }
            catch (ArgumentException)
            {
                ec.Dispose();
            }
            var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(pem);
                return Wrap(rsa, alg, owned: true);
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException)
            {
                rsa.Dispose();
                throw new CorraClientException("The Warehouse MCP private key is not a PKCS#8 PEM P-256 or RSA private key.", e);
            }
#else
            throw new PlatformNotSupportedException("Reading a PEM private key needs .NET 8; on .NET Standard 2.0 use WarehouseMcpSigningKey.FromKey.");
#endif
        }

        internal byte[] Sign(byte[] data)
        {
            if (_ec != null)
            {
#if NET8_0_OR_GREATER
                return _ec.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
#else
                return _ec.SignData(data, HashAlgorithmName.SHA256); // IEEE P1363 (R||S) is the default format
#endif
            }
            return _rsa!.SignData(data, HashAlgorithmName.SHA256, Algorithm == "PS256" ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        }

        /// <summary>Signs a client assertion for <paramref name="clientId"/> to the authorization server <paramref name="audience"/> (its issuer).</summary>
        /// <returns>The compact JWT: header <c>{alg, typ}</c>; claims <c>iss</c> = <c>sub</c> = the client ID, <c>aud</c>, <c>iat</c>, <c>exp</c>, a fresh <c>jti</c>.</returns>
        public string CreateClientAssertion(string clientId, string audience, DateTimeOffset now, TimeSpan lifetime)
        {
            if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(lifetime), "An assertion lives at most 5 minutes.");
            var header = Base64Url(Json(w =>
            {
                w.WriteString("alg", Algorithm);
                w.WriteString("typ", "JWT");
            }));
            var iat = now.ToUnixTimeSeconds();
            var payload = Base64Url(Json(w =>
            {
                w.WriteString("iss", clientId);
                w.WriteString("sub", clientId);
                w.WriteString("aud", audience);
                w.WriteNumber("iat", iat);
                w.WriteNumber("exp", iat + (long)lifetime.TotalSeconds);
                w.WriteString("jti", NewJti());
            }));
            var signingInput = header + "." + payload;
            return signingInput + "." + Base64Url(Sign(Encoding.ASCII.GetBytes(signingInput)));
        }

        /// <summary>Disposes nothing the caller passed in; a key read from PEM is disposed.</summary>
        public void Dispose()
        {
            if (!_owned) return;
            _ec?.Dispose();
            _rsa?.Dispose();
        }

        internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] Json(Action<Utf8JsonWriter> body)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            return ms.ToArray();
        }

        private static string NewJti()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(32);
            foreach (var b in bytes) sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static string? Normalise(string? algorithm)
        {
            if (string.IsNullOrWhiteSpace(algorithm)) return null;
            var a = algorithm!.Trim();
            if (a.Equals("EdDSA", StringComparison.OrdinalIgnoreCase) || a.Equals("Ed25519", StringComparison.OrdinalIgnoreCase)) return "EdDSA";
            var upper = a.ToUpperInvariant();
            if (upper == "ES256" || upper == "RS256" || upper == "PS256") return upper;
            throw new CorraClientException($"Signing algorithm {a} is not one the Warehouse MCP accepts from the SDK for .NET (ES256, RS256 or PS256).");
        }

        // PKCS#8 for Ed25519 carries the OID 1.3.101.112 (06 03 2B 65 70) near its start.
        private static bool IsEd25519(string pem)
        {
            const string begin = "-----BEGIN PRIVATE KEY-----";
            var i = pem.IndexOf(begin, StringComparison.Ordinal);
            if (i < 0) return false;
            var j = pem.IndexOf("-----END", i + begin.Length, StringComparison.Ordinal);
            if (j < 0) return false;
            byte[] der;
            try
            {
                der = Convert.FromBase64String(pem.Substring(i + begin.Length, j - i - begin.Length).Replace("\r", "").Replace("\n", "").Trim());
            }
            catch (FormatException)
            {
                return false;
            }
            for (var k = 0; k + 4 < der.Length && k < 24; k++)
            {
                if (der[k] == 0x06 && der[k + 1] == 0x03 && der[k + 2] == 0x2B && der[k + 3] == 0x65 && der[k + 4] == 0x70) return true;
            }
            return false;
        }

        private static CorraClientException Ed25519NotSupported() => new CorraClientException(
            "The Corra SDK for .NET does not sign with Ed25519 (the .NET base library has no Ed25519). Register a P-256 (ES256) " +
            "or RSA (RS256/PS256) public key for this workload in Corra Data Warehouse (Warehouse MCP > Manage > Rotate).");
    }
}

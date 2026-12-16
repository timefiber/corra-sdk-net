using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corra
{
    /// <summary>
    /// A secret the SDK hands you (for example a database password from sealed delivery). Its <see cref="ToString"/>
    /// is masked, so it never lands in a log or an exception message by accident; call <see cref="Reveal"/> to use it.
    /// </summary>
    [System.Diagnostics.DebuggerDisplay("****")]
    public sealed class CorraSecret
    {
        private readonly string _value;

        /// <summary>Wraps a secret.</summary>
        public CorraSecret(string value)
        {
            _value = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>The secret itself. Store it in your secret store; never log it.</summary>
        public string Reveal() => _value;

        /// <summary>Its length, without revealing it.</summary>
        public int Length => _value.Length;

        /// <summary>Always <c>****</c>.</summary>
        public override string ToString() => "****";
    }

    /// <summary>A sealed secret could not be opened or failed a check (wrong key, a changed message, a binding mismatch).</summary>
    public class CorraSealedSecretException : CorraClientException
    {
        /// <summary>Creates the exception.</summary>
        public CorraSealedSecretException(string message, Exception? innerException = null) : base(message, innerException)
        {
        }
    }
}

namespace Corra.Internal
{
    /// <summary>Base64url without padding (RFC 7515 §2).</summary>
    internal static class Base64Url
    {
        public static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static byte[] Decode(string s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            var b = s.Replace('-', '+').Replace('_', '/');
            switch (b.Length % 4)
            {
                case 2: b += "=="; break;
                case 3: b += "="; break;
                case 1: throw new FormatException("Not base64url.");
            }
            return Convert.FromBase64String(b);
        }
    }

    /// <summary>
    /// Opens a compact JWE sealed to a P-256 key with <c>ECDH-ES+A256KW</c> / <c>A256GCM</c> (RFC 7516, RFC 7518 §4.6
    /// with the Concat KDF, RFC 3394 AES key wrap). .NET 8 and later; on .NET Standard 2.0 (no AES-GCM, no raw ECDH)
    /// it throws <see cref="PlatformNotSupportedException"/>.
    /// </summary>
    internal sealed class SealedRecipient : IDisposable
    {
        public const string Alg = "ECDH-ES+A256KW";
        public const string Enc = "A256GCM";
        internal const string NotSupported =
            "Sealed credential delivery needs AES-GCM and raw ECDH key agreement, which .NET Standard 2.0 does not have: " +
            "run on .NET 8 or later (the Corra.DBaaS package's net8.0 build), or reveal the password in Corra DBaaS.";

#if NET8_0_OR_GREATER
        private readonly ECDiffieHellman _key;

        /// <summary>A fresh P-256 key pair (one per delivery; the private key never leaves this object).</summary>
        public SealedRecipient()
        {
            _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            Kid = Guid.NewGuid().ToString("N");
        }

        /// <summary>The key id sent in the JWK and expected back in the JWE's protected header.</summary>
        public string Kid { get; }

        /// <summary>The public key's coordinates, base64url (JWK <c>x</c>, <c>y</c>).</summary>
        public (string X, string Y) PublicCoordinates()
        {
            var q = _key.ExportParameters(false).Q;
            return (Base64Url.Encode(q.X!), Base64Url.Encode(q.Y!));
        }

        /// <summary>Opens <paramref name="compact"/>, returning the plaintext and the protected header.</summary>
        /// <exception cref="CorraSealedSecretException">Not a JWE for this key, or changed on the way.</exception>
        public byte[] Open(string compact, out JsonElement header)
        {
            var parts = (compact ?? string.Empty).Split('.');
            if (parts.Length != 5) throw new CorraSealedSecretException("The sealed secret is not a compact JWE (5 parts).");
            byte[] z = Array.Empty<byte>(), kek = Array.Empty<byte>(), cek = Array.Empty<byte>();
            try
            {
                using (var doc = JsonDocument.Parse(Base64Url.Decode(parts[0])))
                {
                    header = doc.RootElement.Clone();
                }
                if (Str(header, "alg") != Alg || Str(header, "enc") != Enc)
                {
                    throw new CorraSealedSecretException($"The sealed secret uses alg {Str(header, "alg")} / enc {Str(header, "enc")}; expected {Alg} / {Enc}.");
                }
                if (!header.TryGetProperty("epk", out var epk) || Str(epk, "kty") != "EC" || Str(epk, "crv") != "P-256")
                {
                    throw new CorraSealedSecretException("The sealed secret has no P-256 ephemeral public key (epk).");
                }
                var kid = Str(header, "kid");
                if (kid != null && kid != Kid) throw new CorraSealedSecretException("The sealed secret was sealed to another key (kid).");
                using var peer = ECDiffieHellman.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Base64Url.Decode(Str(epk, "x") ?? ""), Y = Base64Url.Decode(Str(epk, "y") ?? "") },
                });
                z = _key.DeriveRawSecretAgreement(peer.PublicKey);
                var apu = Str(header, "apu") is string u ? Base64Url.Decode(u) : Array.Empty<byte>();
                var apv = Str(header, "apv") is string v ? Base64Url.Decode(v) : Array.Empty<byte>();
                kek = ConcatKdf.Derive(z, Alg, apu, apv, 256);
                cek = AesKeyWrap.Unwrap(kek, Base64Url.Decode(parts[1]));
                var iv = Base64Url.Decode(parts[2]);
                var ciphertext = Base64Url.Decode(parts[3]);
                var tag = Base64Url.Decode(parts[4]);
                if (cek.Length != 32 || iv.Length != 12 || tag.Length != 16) throw new CorraSealedSecretException("The sealed secret's key, IV or tag has the wrong length.");
                var plaintext = new byte[ciphertext.Length];
                using (var gcm = new AesGcm(cek, 16))
                {
                    gcm.Decrypt(iv, ciphertext, tag, plaintext, Encoding.ASCII.GetBytes(parts[0]));
                }
                return plaintext;
            }
            catch (CorraSealedSecretException)
            {
                throw;
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException || e is JsonException || e is ArgumentException)
            {
                throw new CorraSealedSecretException("The sealed secret could not be opened with this call's key (wrong key, or it was changed on the way).", e);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(z);
                CryptographicOperations.ZeroMemory(kek);
                CryptographicOperations.ZeroMemory(cek);
            }
        }

        public void Dispose() => _key.Dispose();
#else
        public SealedRecipient() => throw new PlatformNotSupportedException(NotSupported);

        public string Kid => throw new PlatformNotSupportedException(NotSupported);

        public (string X, string Y) PublicCoordinates() => throw new PlatformNotSupportedException(NotSupported);

        public byte[] Open(string compact, out JsonElement header) => throw new PlatformNotSupportedException(NotSupported);

        public void Dispose() { }
#endif

        internal static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>The Concat KDF of NIST SP 800-56A §5.8.1 as JWA uses it (RFC 7518 §4.6.2), SHA-256.</summary>
    internal static class ConcatKdf
    {
        public static byte[] Derive(byte[] z, string algorithmId, byte[] apu, byte[] apv, int keyBits)
        {
            var alg = Encoding.ASCII.GetBytes(algorithmId);
            var other = new System.IO.MemoryStream();
            void Prefixed(byte[] d) { other.Write(BigEndian(d.Length), 0, 4); other.Write(d, 0, d.Length); }
            Prefixed(alg);
            Prefixed(apu);
            Prefixed(apv);
            other.Write(BigEndian(keyBits), 0, 4);
            var otherInfo = other.ToArray();
            var keyBytes = keyBits / 8;
            var output = new byte[keyBytes];
            using var sha = SHA256.Create();
            var offset = 0;
            for (var counter = 1; offset < keyBytes; counter++)
            {
                var input = new byte[4 + z.Length + otherInfo.Length];
                Buffer.BlockCopy(BigEndian(counter), 0, input, 0, 4);
                Buffer.BlockCopy(z, 0, input, 4, z.Length);
                Buffer.BlockCopy(otherInfo, 0, input, 4 + z.Length, otherInfo.Length);
                var hash = sha.ComputeHash(input);
                var n = Math.Min(hash.Length, keyBytes - offset);
                Buffer.BlockCopy(hash, 0, output, offset, n);
                offset += n;
            }
            return output;
        }

        private static byte[] BigEndian(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    }

    /// <summary>AES key wrap, RFC 3394 (the default IV A6A6A6A6A6A6A6A6).</summary>
    internal static class AesKeyWrap
    {
        private static readonly byte[] DefaultIv = { 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6 };

        public static byte[] Wrap(byte[] kek, byte[] keyData)
        {
            if (keyData.Length % 8 != 0 || keyData.Length < 16) throw new ArgumentException("Key data must be a multiple of 64 bits, at least 128.");
            var n = keyData.Length / 8;
            var a = (byte[])DefaultIv.Clone();
            var r = new byte[n][];
            for (var i = 0; i < n; i++) { r[i] = new byte[8]; Buffer.BlockCopy(keyData, i * 8, r[i], 0, 8); }
            using var aes = Ecb(kek, encrypt: true);
            var block = new byte[16];
            var outBlock = new byte[16];
            for (var j = 0; j <= 5; j++)
            {
                for (var i = 0; i < n; i++)
                {
                    Buffer.BlockCopy(a, 0, block, 0, 8);
                    Buffer.BlockCopy(r[i], 0, block, 8, 8);
                    aes.TransformBlock(block, 0, 16, outBlock, 0);
                    var t = (long)(n * j + i + 1);
                    Buffer.BlockCopy(outBlock, 0, a, 0, 8);
                    Xor(a, t);
                    Buffer.BlockCopy(outBlock, 8, r[i], 0, 8);
                }
            }
            var result = new byte[8 * (n + 1)];
            Buffer.BlockCopy(a, 0, result, 0, 8);
            for (var i = 0; i < n; i++) Buffer.BlockCopy(r[i], 0, result, 8 * (i + 1), 8);
            return result;
        }

        /// <exception cref="CryptographicException">The integrity check failed (wrong key, or the data changed).</exception>
        public static byte[] Unwrap(byte[] kek, byte[] wrapped)
        {
            if (wrapped.Length % 8 != 0 || wrapped.Length < 24) throw new CryptographicException("Wrapped key has the wrong length.");
            var n = wrapped.Length / 8 - 1;
            var a = new byte[8];
            Buffer.BlockCopy(wrapped, 0, a, 0, 8);
            var r = new byte[n][];
            for (var i = 0; i < n; i++) { r[i] = new byte[8]; Buffer.BlockCopy(wrapped, 8 * (i + 1), r[i], 0, 8); }
            using var aes = Ecb(kek, encrypt: false);
            var block = new byte[16];
            var outBlock = new byte[16];
            for (var j = 5; j >= 0; j--)
            {
                for (var i = n - 1; i >= 0; i--)
                {
                    var t = (long)(n * j + i + 1);
                    Xor(a, t);
                    Buffer.BlockCopy(a, 0, block, 0, 8);
                    Buffer.BlockCopy(r[i], 0, block, 8, 8);
                    aes.TransformBlock(block, 0, 16, outBlock, 0);
                    Buffer.BlockCopy(outBlock, 0, a, 0, 8);
                    Buffer.BlockCopy(outBlock, 8, r[i], 0, 8);
                }
            }
            var diff = 0;
            for (var i = 0; i < 8; i++) diff |= a[i] ^ DefaultIv[i];
            if (diff != 0) throw new CryptographicException("AES key unwrap integrity check failed.");
            var result = new byte[8 * n];
            for (var i = 0; i < n; i++) Buffer.BlockCopy(r[i], 0, result, 8 * i, 8);
            return result;
        }

        private static ICryptoTransform Ecb(byte[] kek, bool encrypt)
        {
            var aes = Aes.Create(); // the transform keeps its own copy of the key
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            aes.Key = kek;
            return encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();
        }

        private static void Xor(byte[] a, long t)
        {
            for (var k = 0; k < 8; k++) a[7 - k] ^= (byte)(t >> (8 * k));
        }
    }
}

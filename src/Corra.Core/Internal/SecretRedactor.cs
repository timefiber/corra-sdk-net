using System.Text.RegularExpressions;

namespace Corra.Internal
{
    /// <summary>
    /// Masks secrets in any text the SDK logs or puts in an exception message: bearer tokens, HTTP
    /// Basic credentials, secret access keys and token-endpoint answers.
    /// </summary>
    public static class SecretRedactor
    {
        private const string Mask = "***";

        private static readonly Regex[] Patterns =
        {
            // Authorization: Bearer <token> / Basic <b64>
            new Regex(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9\-._~+/=]{8,}", RegexOptions.CultureInvariant),
            // key=value or "key": "value" for secret-bearing names
            new Regex(@"(?i)(""?(?:corra_secret_access_key|secret_access_key|secretaccesskey|client_secret|access_token|refresh_token|password)""?\s*[:=]\s*""?)([^""\s,;&}]+)", RegexOptions.CultureInvariant),
            // A JWT anywhere.
            new Regex(@"eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}", RegexOptions.CultureInvariant),
        };

        /// <summary>Returns <paramref name="text"/> with every secret replaced by <c>***</c>.</summary>
        public static string Redact(string? text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            var result = text!;
            result = Patterns[0].Replace(result, m => m.Groups[1].Value + " " + Mask);
            result = Patterns[1].Replace(result, m => m.Groups[1].Value + Mask);
            result = Patterns[2].Replace(result, Mask);
            return result;
        }

        /// <summary>A secret's safe description: its length only.</summary>
        public static string Describe(string? secret) => secret == null ? "(none)" : $"({secret.Length} characters, hidden)";
    }
}

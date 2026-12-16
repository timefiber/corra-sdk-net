using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corra
{
    /// <summary>The base of every request class, like <c>AmazonWebServiceRequest</c>.</summary>
    public abstract class CorraWebServiceRequest
    {
    }

    /// <summary>What every answer carries besides its data (also on <see cref="CorraServiceException.ResponseMetadata"/>).</summary>
    public sealed class ResponseMetadata
    {
        /// <summary>The request ID Corra gave the call (<c>X-Request-Id</c>, DBaaS <c>Corra-Request-Id</c>); quote it to Timefiber support.</summary>
        public string? RequestId { get; set; }

        /// <summary>The HTTP status of the answer.</summary>
        public int HttpStatusCode { get; set; }

        /// <summary>
        /// <c>true</c> when Corra answered a repeated call (same <c>Idempotency-Key</c>) with its remembered first answer
        /// (<c>Idempotency-Replayed: true</c>, or Corra DBaaS's alias <c>Idempotent-Replayed: true</c>).
        /// </summary>
        public bool IdempotencyReplayed { get; set; }

        /// <summary>How many attempts the call took (1 when no retry was needed).</summary>
        public int Attempts { get; set; }

        /// <summary>Where the access key stands against its rate limit (<c>RateLimit-Policy</c> / <c>RateLimit</c>); <c>null</c> when Corra sent neither.</summary>
        public RateLimitInfo? RateLimit { get; set; }

        /// <summary>Set when Corra marks the call deprecated (<c>Deprecation</c>, <c>Sunset</c>, <c>Link rel="deprecation"</c>); else <c>null</c>.</summary>
        public DeprecationInfo? Deprecation { get; set; }
    }

    /// <summary>
    /// The IETF RateLimit header fields, as Corra sends them: <c>RateLimit-Policy: "access-key";q=100;w=60</c> and
    /// <c>RateLimit: "access-key";r=97;t=42</c>. A value Corra did not send (or sent malformed) is <c>null</c>.
    /// </summary>
    public sealed class RateLimitInfo
    {
        /// <summary>The policy's name, for example <c>access-key</c>.</summary>
        public string? Policy { get; set; }

        /// <summary>Calls allowed per window (<c>q</c>).</summary>
        public long? Limit { get; set; }

        /// <summary>The window, in seconds (<c>w</c>).</summary>
        public long? WindowSeconds { get; set; }

        /// <summary>Calls left in this window (<c>r</c>).</summary>
        public long? Remaining { get; set; }

        /// <summary>Seconds until the window resets (<c>t</c>).</summary>
        public long? ResetSeconds { get; set; }

        /// <inheritdoc />
        public override string ToString() => $"{Policy}: {Remaining}/{Limit} left, window {WindowSeconds} s, resets in {ResetSeconds} s";
    }

    /// <summary>Corra marks the call deprecated (RFC 9745 <c>Deprecation</c>, RFC 8594 <c>Sunset</c>, <c>Link rel="deprecation"</c>).</summary>
    public sealed class DeprecationInfo
    {
        /// <summary>The <c>Deprecation</c> header as sent (an RFC 9745 date such as <c>@1767225600</c>, or <c>true</c>); <c>null</c> when only Sunset/Link came.</summary>
        public string? Deprecation { get; set; }

        /// <summary>The <c>Sunset</c> header as sent (an HTTP date): when the call stops working.</summary>
        public string? Sunset { get; set; }

        /// <summary>The <c>Link</c> with <c>rel="deprecation"</c>: where to read what to use instead.</summary>
        public string? Link { get; set; }
    }

    /// <summary>The base of every response class, like <c>AmazonWebServiceResponse</c>.</summary>
    public abstract class CorraWebServiceResponse
    {
        /// <summary>The request ID and other call metadata.</summary>
        [JsonIgnore]
        public ResponseMetadata ResponseMetadata { get; set; } = new ResponseMetadata();

        /// <summary>The HTTP status of the answer.</summary>
        [JsonIgnore]
        public HttpStatusCode HttpStatusCode { get; set; }

        /// <summary>The answer's length in bytes.</summary>
        [JsonIgnore]
        public long ContentLength { get; set; }
    }

    /// <summary>
    /// A string enumeration that tolerates values this SDK version does not know (Corra may add values
    /// within a contract version), like <c>Amazon.Runtime.ConstantClass</c>.
    /// </summary>
    [JsonConverter(typeof(ConstantClassConverterFactory))]
    public abstract class ConstantClass : IEquatable<ConstantClass>
    {
        /// <summary>Creates a value.</summary>
        protected ConstantClass(string value)
        {
            Value = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>The value on the wire, for example <c>uploaded</c>.</summary>
        public string Value { get; }

        /// <summary>The known value equal to <paramref name="value"/>, or a new instance holding it.</summary>
        protected static T FindValue<T>(string value) where T : ConstantClass
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            foreach (var known in KnownValues<T>())
            {
                if (string.Equals(known.Value, value, StringComparison.OrdinalIgnoreCase)) return known;
            }
            return (T)Activator.CreateInstance(typeof(T), value)!;
        }

        /// <summary>The values this SDK version knows for <typeparamref name="T"/>.</summary>
        public static IEnumerable<T> KnownValues<T>() where T : ConstantClass =>
            typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(T))
                .Select(f => (T)f.GetValue(null)!);

        /// <summary>The value.</summary>
        public static implicit operator string?(ConstantClass? value) => value?.Value;

        /// <summary>Equal by value (case-insensitive).</summary>
        public static bool operator ==(ConstantClass? a, ConstantClass? b) => ReferenceEquals(a, b) || (a is object && a.Equals(b));

        /// <summary>Not equal by value.</summary>
        public static bool operator !=(ConstantClass? a, ConstantClass? b) => !(a == b);

        /// <inheritdoc />
        public bool Equals(ConstantClass? other) =>
            other is object && other.GetType() == GetType() && string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as ConstantClass);

        /// <inheritdoc />
        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

        /// <inheritdoc />
        public override string ToString() => Value;
    }

    /// <summary>JSON for every <see cref="ConstantClass"/>: a plain string.</summary>
    public sealed class ConstantClassConverterFactory : JsonConverterFactory
    {
        /// <inheritdoc />
        public override bool CanConvert(Type typeToConvert) => typeof(ConstantClass).IsAssignableFrom(typeToConvert) && !typeToConvert.IsAbstract;

        /// <inheritdoc />
        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(typeToConvert))!;

        private sealed class Converter<T> : JsonConverter<T> where T : ConstantClass
        {
            private static readonly MethodInfo Find = typeof(ConstantClass)
                .GetMethod("FindValue", BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(T));

            public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.Null) return null;
                var s = reader.TokenType == JsonTokenType.String ? reader.GetString()! : JsonDocument.ParseValue(ref reader).RootElement.ToString();
                return (T)Find.Invoke(null, new object[] { s })!;
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
        }
    }
}

namespace Corra.Internal
{
    /// <summary>The SDK's JSON settings.</summary>
    public static class CorraJson
    {
        /// <summary>Explicit property names (from the contract), nulls left out of requests.</summary>
        public static readonly JsonSerializerOptions Options = Create();

        private static JsonSerializerOptions Create()
        {
            var o = new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNameCaseInsensitive = false,
                ReadCommentHandling = JsonCommentHandling.Disallow,
            };
            o.Converters.Add(new ConstantClassConverterFactory());
            return o;
        }
    }
}

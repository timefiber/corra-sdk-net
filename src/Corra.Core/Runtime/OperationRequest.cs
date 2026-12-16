using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Corra.Internal;

namespace Corra.Internal
{
    /// <summary>A contract operation, as the generated clients describe it.</summary>
    public sealed class OperationInfo
    {
        /// <summary>Describes an operation; retry-safe when its method is GET, HEAD, PUT or DELETE.</summary>
        public OperationInfo(string name, string method, bool planned, string? idempotencyHeader)
            : this(name, method, planned, idempotencyHeader, IsIdempotentMethod(method))
        {
        }

        /// <summary>Describes an operation.</summary>
        /// <param name="name">The contract's operationId.</param>
        /// <param name="method">The HTTP method.</param>
        /// <param name="planned"><c>x-corra-availability: planned</c>.</param>
        /// <param name="idempotencyHeader">The idempotency header it takes, or <c>null</c>.</param>
        /// <param name="idempotent">Retry-safe like a GET: GET/HEAD/PUT/DELETE, or <c>x-corra-idempotent: true</c>.</param>
        public OperationInfo(string name, string method, bool planned, string? idempotencyHeader, bool idempotent)
        {
            Name = name;
            Method = method;
            Planned = planned;
            IdempotencyHeader = idempotencyHeader;
            Idempotent = idempotent;
        }

        private static bool IsIdempotentMethod(string method) =>
            method == "GET" || method == "HEAD" || method == "PUT" || method == "DELETE";

        /// <summary>The contract's operationId.</summary>
        public string Name { get; }

        /// <summary>GET, POST, PUT, PATCH or DELETE.</summary>
        public string Method { get; }

        /// <summary><c>x-corra-availability: planned</c>.</summary>
        public bool Planned { get; }

        /// <summary>The idempotency header the operation takes (<c>Idempotency-Key</c>), or <c>null</c>.</summary>
        public string? IdempotencyHeader { get; }

        /// <summary>
        /// Whether a failure after the request may have reached Corra (500, 502, 504, a read timeout) can be retried:
        /// GET/HEAD/PUT/DELETE and operations the contract marks <c>x-corra-idempotent: true</c>. Calls carrying an
        /// Idempotency-Key are retry-safe too.
        /// </summary>
        public bool Idempotent { get; }
    }

    /// <summary>One call, marshalled from a request object by generated code. Not for application use.</summary>
    public sealed class OperationRequest
    {
        private readonly StringBuilder _path = new StringBuilder();
        private Func<HttpContent>? _content;

        /// <summary>Starts a call.</summary>
        public OperationRequest(OperationInfo operation)
        {
            Operation = operation;
        }

        /// <summary>The operation.</summary>
        public OperationInfo Operation { get; }

        /// <summary>The query string's parameters, in order.</summary>
        public List<KeyValuePair<string, string>> Query { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>Headers to send.</summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The path after the API base, with its parameters filled and escaped.</summary>
        public string Path => _path.ToString();

        /// <summary>Whether the body can be sent again on a retry.</summary>
        public bool CanRetry { get; private set; } = true;

        /// <summary>Appends a path template, filling <c>{name}</c> from <paramref name="values"/>.</summary>
        /// <exception cref="ArgumentException">A path parameter is missing or empty.</exception>
        public OperationRequest SetPath(string template, params (string Name, object? Value)[] values)
        {
            var path = template;
            foreach (var (name, value) in values)
            {
                var s = Format(value);
                if (string.IsNullOrEmpty(s)) throw new ArgumentException($"{Operation.Name}: '{name}' is required.", name);
                path = path.Replace("{" + name + "}", Uri.EscapeDataString(s!));
            }
            _path.Append(path);
            return this;
        }

        /// <summary>Adds a query parameter when it has a value (lists: repeated, or comma-joined when <paramref name="explode"/> is false).</summary>
        public void AddQuery(string name, object? value, bool explode = true)
        {
            if (value == null) return;
            if (value is System.Collections.IEnumerable list && !(value is string))
            {
                var items = list.Cast<object?>().Select(Format).Where(s => s != null).ToList();
                if (items.Count == 0) return;
                if (explode) foreach (var i in items) Query.Add(new KeyValuePair<string, string>(name, i!));
                else Query.Add(new KeyValuePair<string, string>(name, string.Join(",", items)));
                return;
            }
            var formatted = Format(value);
            if (formatted != null) Query.Add(new KeyValuePair<string, string>(name, formatted));
        }

        /// <summary>Adds a header when it has a value.</summary>
        public void AddHeader(string name, object? value)
        {
            var s = Format(value);
            if (s != null) Headers[name] = s;
        }

        /// <summary>A JSON body: the request object's body properties.</summary>
        public void SetJsonBody(object body, Type type)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, type, CorraJson.Options);
            _content = () =>
            {
                var c = new ByteArrayContent(bytes);
                c.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                return c;
            };
        }

        /// <summary>A raw body. A seekable stream is rewound for each retry; a forward-only one is sent once.</summary>
        public void SetStreamBody(Stream stream, string contentType, long? length)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            var start = stream.CanSeek ? stream.Position : 0;
            CanRetry = stream.CanSeek;
            _content = () =>
            {
                if (stream.CanSeek) stream.Position = start;
                var c = new StreamContent(new NonClosingStream(stream));
                c.Headers.ContentType = new MediaTypeHeaderValue(contentType);
                var len = length ?? (stream.CanSeek ? stream.Length - start : (long?)null);
                if (len.HasValue) c.Headers.ContentLength = len;
                return c;
            };
        }

        internal HttpContent? CreateContent() => _content?.Invoke();

        /// <summary>The wire form of a value: strings as is, booleans lower-case, times RFC 3339 UTC, enumerations by value.</summary>
        public static string? Format(object? value)
        {
            switch (value)
            {
                case null: return null;
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case DateTimeOffset d: return d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
                case DateTime d: return new DateTimeOffset(d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
                case ConstantClass c: return c.Value;
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return value.ToString();
            }
        }
    }

    /// <summary>Lets HttpClient read a caller's stream without closing it.</summary>
    internal sealed class NonClosingStream : Stream
    {
        private readonly Stream _inner;

        public NonClosingStream(Stream inner) { _inner = inner; }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { }
    }
}

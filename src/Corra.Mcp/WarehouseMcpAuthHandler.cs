using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Corra.Mcp
{
    /// <summary>
    /// The MCP transport's HTTP handler: puts the workload's bearer token on every request and, when the endpoint answers
    /// <c>401</c> (a token revoked or expired early), drops it, gets a new one and sends the request once more. Use it as
    /// the handler of the <see cref="HttpClient"/> you give the official MCP SDK's <c>HttpClientTransport</c>.
    /// </summary>
    public sealed class WarehouseMcpAuthHandler : DelegatingHandler
    {
        private readonly WarehouseMcpTokenProvider _tokens;
        private readonly bool _disposeInner;

        /// <summary>Creates the handler.</summary>
        /// <param name="tokens">The workload's token provider.</param>
        /// <param name="innerHandler">The handler that sends the requests.</param>
        /// <param name="disposeInnerHandler">Whether disposing this handler disposes <paramref name="innerHandler"/>.</param>
        public WarehouseMcpAuthHandler(WarehouseMcpTokenProvider tokens, HttpMessageHandler innerHandler, bool disposeInnerHandler = true)
            : base(innerHandler)
        {
            _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _disposeInner = disposeInnerHandler;
        }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[]? body = null;
            if (request.Content != null)
            {
                body = await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                var buffered = new ByteArrayContent(body);
                foreach (var h in request.Content.Headers) buffered.Headers.TryAddWithoutValidation(h.Key, h.Value);
                request.Content = buffered;
            }
            var token = await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

            response.Dispose();
            _tokens.Invalidate(token);
            using var again = Clone(request, body);
            again.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false));
            return await base.SendAsync(again, cancellationToken).ConfigureAwait(false);
        }

        private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? body)
        {
            var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
            foreach (var h in request.Headers)
            {
                if (!string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase)) copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            if (body != null && request.Content != null)
            {
                copy.Content = new ByteArrayContent(body);
                foreach (var h in request.Content.Headers) copy.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            return copy;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (_disposeInner) base.Dispose(disposing);
        }
    }
}

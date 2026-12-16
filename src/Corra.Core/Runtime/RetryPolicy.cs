using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Corra
{
    /// <summary>
    /// The SDK's retry rules (standard mode), the same in every Corra SDK, shared by every client and the token exchange:
    /// <list type="bullet">
    /// <item>connection failures (nothing reached Corra), <c>429</c> and <c>503</c>: always retried;</item>
    /// <item><c>500</c>, <c>502</c>, <c>504</c> and read timeouts: only for retry-safe calls, that is GET/HEAD/PUT/DELETE,
    /// operations the contract marks <c>x-corra-idempotent: true</c>, and calls carrying an <c>Idempotency-Key</c>;</item>
    /// <item><c>409 IDEMPOTENCY_KEY_IN_USE</c> (DBaaS <c>idempotency_request_in_progress</c>): retried with the same key;</item>
    /// <item>back-off: full jitter, <c>random(0, min(20 s, 0.5 s × 2^retry))</c>; <c>Retry-After</c> (or a problem's
    /// <c>retry_after_seconds</c>) is honoured up to 120 s; a longer one is not waited for: the error is thrown at once.</item>
    /// </list>
    /// </summary>
    internal static class RetryPolicy
    {
        /// <summary>The first retry's back-off ceiling; doubles per retry up to <see cref="ClientConfig.MaxBackoff"/>.</summary>
        internal static readonly TimeSpan Base = TimeSpan.FromMilliseconds(500);

        /// <summary>The longest Retry-After the SDK waits for; a longer one ends the call with its error.</summary>
        internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(120);

        // Tests replace these to run without real waits.
        internal static Func<TimeSpan, CancellationToken, Task> Delay = (d, ct) => Task.Delay(d, ct);
        internal static Func<double> Random01 = () => ThreadSafeRandom.NextDouble();

        /// <summary>Whether an HTTP status may be retried for a call that is (or is not) retry-safe.</summary>
        public static bool IsRetryableStatus(int status, bool retrySafe) =>
            status == 429 || status == 503 || (retrySafe && (status == 500 || status == 502 || status == 504));

        /// <summary>A 409 that says the same Idempotency-Key is still being worked on: retry with the same key.</summary>
        public static bool IsKeyInUse(int status, string? code) =>
            status == 409 && (string.Equals(code, "IDEMPOTENCY_KEY_IN_USE", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(code, "idempotency_request_in_progress", StringComparison.Ordinal));

        public static int MaxAttempts(ClientConfig config) => config.RetryMode == RequestRetryMode.None ? 1 : config.MaxErrorRetry + 1;

        /// <summary>The back-off before attempt <paramref name="nextAttempt"/> (2, 3, …), full jitter, at most <see cref="ClientConfig.MaxBackoff"/>.</summary>
        public static TimeSpan Backoff(int nextAttempt, ClientConfig config)
        {
            var ceiling = Math.Min(config.MaxBackoff.TotalMilliseconds, Base.TotalMilliseconds * Math.Pow(2, nextAttempt - 2));
            return TimeSpan.FromMilliseconds(Random01() * ceiling);
        }

        /// <summary>
        /// The wait before the next attempt: the server's <paramref name="retryAfter"/> when it sent one, else the back-off.
        /// <c>null</c>: the server asked for a longer wait than <see cref="MaxRetryAfter"/>, so do not retry.
        /// </summary>
        public static TimeSpan? Wait(int nextAttempt, ClientConfig config, TimeSpan? retryAfter)
        {
            if (retryAfter.HasValue) return retryAfter.Value > MaxRetryAfter ? (TimeSpan?)null : retryAfter.Value;
            return Backoff(nextAttempt, config);
        }

        /// <summary><c>Retry-After</c> as a delay (seconds or an HTTP date), or <c>null</c>.</summary>
        public static TimeSpan? ReadRetryAfter(HttpResponseMessage? response)
        {
            if (response == null) return null;
            var ra = response.Headers.RetryAfter;
            if (ra != null)
            {
                if (ra.Delta.HasValue) return ra.Delta.Value < TimeSpan.Zero ? TimeSpan.Zero : ra.Delta.Value;
                if (ra.Date.HasValue)
                {
                    var d = ra.Date.Value - DateTimeOffset.UtcNow;
                    return d < TimeSpan.Zero ? TimeSpan.Zero : d;
                }
            }
            if (response.Headers.TryGetValues("Retry-After", out var values))
            {
                foreach (var v in values)
                {
                    if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) && secs >= 0) return TimeSpan.FromSeconds(secs);
                }
            }
            return null;
        }

        /// <summary>
        /// Whether a transport failure happened before the request reached Corra (a connection failure: always safe to
        /// retry) rather than while waiting for or reading the answer (only safe for retry-safe calls).
        /// </summary>
        public static bool IsConnectFailure(Exception e)
        {
#if NET8_0_OR_GREATER
            if (e is HttpRequestException hre &&
                (hre.HttpRequestError == HttpRequestError.ConnectionError || hre.HttpRequestError == HttpRequestError.NameResolutionError))
            {
                return true;
            }
#endif
            for (var inner = e; inner != null; inner = inner.InnerException)
            {
                if (inner is SocketException se)
                {
                    return se.SocketErrorCode == SocketError.ConnectionRefused || se.SocketErrorCode == SocketError.HostNotFound ||
                           se.SocketErrorCode == SocketError.HostUnreachable || se.SocketErrorCode == SocketError.NetworkUnreachable ||
                           se.SocketErrorCode == SocketError.TryAgain || se.SocketErrorCode == SocketError.TimedOut;
                }
                if (inner is IOException) return false;
            }
            return false;
        }
    }

    internal static class ThreadSafeRandom
    {
        [ThreadStatic] private static Random? _local;
        private static int _seed = Environment.TickCount;

        public static double NextDouble() => (_local ??= new Random(Interlocked.Increment(ref _seed))).NextDouble();
    }
}

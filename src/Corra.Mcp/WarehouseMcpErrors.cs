using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace Corra.Mcp
{
    /// <summary><c>invalid_client</c>: the assertion or certificate was refused, or the workload is unknown, revoked or expired (HTTP 401).</summary>
    public class InvalidClientException : CorraAuthenticationException
    {
        /// <summary>Creates the exception.</summary>
        public InvalidClientException(string message, string errorCode, HttpStatusCode statusCode, string? requestId)
            : base(message, errorCode, statusCode, requestId) { }
    }

    /// <summary><c>invalid_target</c>: the <c>resource</c> is not this endpoint's URL.</summary>
    public class InvalidTargetException : ValidationException
    {
        /// <summary>Creates the exception.</summary>
        public InvalidTargetException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary><c>invalid_request</c>: the token request is malformed.</summary>
    public class InvalidRequestException : ValidationException
    {
        /// <summary>Creates the exception.</summary>
        public InvalidRequestException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary><c>invalid_scope</c>: the scope asked for lacks <c>warehouse:metrics</c> (the message says what to ask for).</summary>
    public class InvalidScopeException : ValidationException
    {
        /// <summary>Creates the exception.</summary>
        public InvalidScopeException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary><c>unsupported_grant_type</c>.</summary>
    public class UnsupportedGrantTypeException : ValidationException
    {
        /// <summary>Creates the exception.</summary>
        public UnsupportedGrantTypeException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary><c>unauthorized_client</c>: the workload has not passed its bounded test in Corra Data Warehouse yet.</summary>
    public class UnauthorizedClientException : AccessDeniedException
    {
        /// <summary>Creates the exception.</summary>
        public UnauthorizedClientException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary><c>temporarily_unavailable</c>: the endpoint is draining, drained or paused; wait <see cref="CorraServiceException.RetryAfterSeconds"/>.</summary>
    public class TemporarilyUnavailableException : ServiceUnavailableException
    {
        /// <summary>Creates the exception.</summary>
        public TemporarilyUnavailableException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>
    /// Maps Warehouse MCP refusals to the Corra SDK's exceptions: token-endpoint errors (RFC 6749) and tool results with
    /// <c>isError</c>. A refused tool call throws its category's exception (<see cref="AccessDeniedException"/>,
    /// <see cref="ThrottlingException"/>, <see cref="ServiceUnavailableException"/>, <see cref="ResourceNotFoundException"/>,
    /// <see cref="ValidationException"/>, <see cref="AuthenticationException"/>) whose <see cref="CorraServiceException.ErrorCode"/>
    /// is the deny <c>reason</c> or failure <c>code</c>, whose <see cref="CorraServiceException.Details"/> is the whole result
    /// document, and whose <see cref="CorraServiceException.RequestId"/> is its <c>call_id</c>. The HTTP status of such an
    /// exception is its category's (the MCP answer itself was 200).
    /// </summary>
    public static class WarehouseMcpErrors
    {
        /// <summary>The exception for a token-endpoint error answer.</summary>
        public static CorraServiceException FromTokenError(int status, string? error, string? description, string? requestId, int? retryAfterSeconds = null)
        {
            var code = string.IsNullOrEmpty(error) ? "HTTP_" + status.ToString(System.Globalization.CultureInfo.InvariantCulture) : error!;
            var message = "The Warehouse MCP token endpoint refused the workload (" + code + ")" +
                          (string.IsNullOrEmpty(description) ? "." : ": " + description);
            var s = (HttpStatusCode)status;
            CorraServiceException e = code switch
            {
                "invalid_client" => new InvalidClientException(message, code, s, requestId),
                "invalid_target" => new InvalidTargetException(message, code, s, requestId),
                "invalid_request" => new InvalidRequestException(message, code, s, requestId),
                "invalid_scope" => new InvalidScopeException(message, code, s, requestId),
                "unsupported_grant_type" => new UnsupportedGrantTypeException(message, code, s, requestId),
                "unauthorized_client" => new UnauthorizedClientException(message, code, s, requestId),
                "temporarily_unavailable" => new TemporarilyUnavailableException(message, code, s, requestId),
                _ => CommonExceptions.Create(null, message, code, s, requestId, null),
            };
            if (retryAfterSeconds != null) e.Fill(new ErrorInfo { RequestId = requestId, RetryAfterSeconds = retryAfterSeconds }, null);
            return e;
        }

        /// <summary>The exception for a tool result with <c>isError</c>; <c>null</c> when the call succeeded.</summary>
        public static CorraServiceException? FromToolResult(string tool, CallToolResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (result.IsError != true) return null;
            var text = string.Join("\n", (result.Content ?? Array.Empty<ContentBlock>()).OfType<TextContentBlock>().Select(t => t.Text));
            if (result.StructuredContent is not JsonElement doc || doc.ValueKind != JsonValueKind.Object)
            {
                // The SDK refused the arguments against the tool's input schema: nothing was recorded or counted.
                return new ValidationException($"{tool}: the arguments do not match the tool's input schema. {text}".Trim(),
                    "INVALID_ARGUMENTS", HttpStatusCode.BadRequest, null);
            }
            var details = doc.Clone();
            var callId = McpDiscovery.Str(doc, "call_id")
                         ?? (doc.TryGetProperty("evidence", out var ev) && ev.ValueKind == JsonValueKind.Object ? McpDiscovery.Str(ev, "call_id") : null);
            if (doc.TryGetProperty("denied", out var denied) && denied.ValueKind == JsonValueKind.True)
            {
                var reason = McpDiscovery.Str(doc, "reason") ?? "denied";
                var label = McpDiscovery.Str(doc, "reason_label") ?? reason;
                var message = $"{tool} refused: {label} (policy {McpDiscovery.Str(doc, "policy") ?? "unknown"}, deny event {McpDiscovery.Str(doc, "deny_event_id") ?? "none"}).";
                var status = reason == "budget_reached" ? 429 : 403;
                return CommonExceptions.Create(null, message, reason, (HttpStatusCode)status, callId, details);
            }
            var code = McpDiscovery.Str(doc, "code") ?? "TOOL_FAILED";
            var failure = $"{tool} failed ({code}): {McpDiscovery.Str(doc, "message") ?? text}";
            return CommonExceptions.Create(null, failure, code, (HttpStatusCode)FailureStatus(code), callId, details);
        }

        /// <summary>The HTTP status category a tool failure code stands for.</summary>
        internal static int FailureStatus(string code)
        {
            switch (code)
            {
                case "PRINCIPAL_NOT_READY":
                case "DOWNSTREAM_UNAVAILABLE":
                case "CUT_OFF":
                case "ENDPOINT_NOT_SERVING":
                    return 503;
                case "NOT_FOUND":
                    return 404;
                case "VALIDATION_FAILED":
                case "SQL_REJECTED":
                    return 400;
                case "QUERY_DENIED":
                case "TOOL_NOT_GRANTED":
                case "INSUFFICIENT_SCOPE":
                    return 403;
                case "WORKLOAD_NOT_ACTIVE":
                case "WORKLOAD_EXPIRED":
                case "WORKLOAD_REVOKED":
                case "WORKLOAD_NOT_FOUND":
                    return 401;
                default:
                    return 200; // no category: CorraServiceException
            }
        }
    }
}

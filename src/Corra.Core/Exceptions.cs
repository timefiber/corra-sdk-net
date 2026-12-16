using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;

namespace Corra
{
    /// <summary>The base of every exception the Corra SDK throws.</summary>
    public abstract class CorraException : Exception
    {
        /// <summary>Creates the exception.</summary>
        protected CorraException(string message, Exception? innerException = null)
            : base(Internal.SecretRedactor.Redact(message), innerException)
        {
        }
    }

    /// <summary>
    /// The SDK got no usable answer from Corra: no credentials, no region, a network failure after
    /// every retry, a timeout, or a local check (for example a file that is not CSV).
    /// </summary>
    public class CorraClientException : CorraException
    {
        /// <summary>Creates the exception.</summary>
        public CorraClientException(string message, Exception? innerException = null) : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// The operation is in the product's public contract but marked
    /// <c>x-corra-availability: planned</c>: the product does not accept access-key tokens for it yet.
    /// The SDK refuses it before sending anything. Set <see cref="ClientConfig.EnablePlannedOperations"/>
    /// to call it anyway (pre-release testing against a cell that already serves it).
    /// </summary>
    public class CorraOperationNotAvailableException : CorraClientException
    {
        /// <summary>Creates the exception.</summary>
        public CorraOperationNotAvailableException(string serviceName, string operationName)
            : base($"{serviceName} operation {operationName} is planned and not yet available to access keys " +
                   "(x-corra-availability: planned). It becomes available in a later SDK release; to call it anyway " +
                   "against a cell that already serves it, set EnablePlannedOperations = true on the client config " +
                   "(or CORRA_ENABLE_PLANNED_OPERATIONS=true).")
        {
            ServiceName = serviceName;
            OperationName = operationName;
        }

        /// <summary>The product, for example <c>Corra Intelligence</c>.</summary>
        public string ServiceName { get; }

        /// <summary>The contract's operation id, for example <c>ListWorkspaces</c>.</summary>
        public string OperationName { get; }
    }

    /// <summary>A waiter gave up: the resource reached a state it will not leave, it is gone (404), or the wait ran out of time.</summary>
    public class CorraWaiterException : CorraClientException
    {
        /// <summary>Creates the exception.</summary>
        public CorraWaiterException(string message, object? lastResponse, bool timedOut, Exception? innerException = null)
            : base(message, innerException)
        {
            LastResponse = lastResponse;
            TimedOut = timedOut;
        }

        /// <summary>The last answer the waiter read (cast it to the operation's response type); <c>null</c> after a 404.</summary>
        public object? LastResponse { get; }

        /// <summary><c>true</c> when the wait ran out of time; <c>false</c> when a failure state was reached.</summary>
        public bool TimedOut { get; }
    }

    /// <summary>One field-level error of an RFC 9457 problem (<c>errors[]</c>, Corra DBaaS).</summary>
    public sealed class ProblemFieldError
    {
        /// <summary>Creates it.</summary>
        public ProblemFieldError(string? pointer, string? code, string? message)
        {
            Pointer = pointer;
            Code = code;
            Message = message;
        }

        /// <summary>A JSON Pointer into the request body, or <c>#/query/&lt;name&gt;</c> / <c>#/header/&lt;name&gt;</c>.</summary>
        public string? Pointer { get; }

        /// <summary>The validation keyword or domain code, for example <c>required</c>, <c>name_taken</c>.</summary>
        public string? Code { get; }

        /// <summary>What is wrong.</summary>
        public string? Message { get; }

        /// <inheritdoc />
        public override string ToString() => $"{Pointer}: {Code} {Message}";
    }

    /// <summary>
    /// Corra answered and refused the request. Branch on <see cref="ErrorCode"/> (stable, for example
    /// <c>FOLDER_NOT_PERMITTED</c>) or catch a category (<see cref="ValidationException"/>, <see cref="AccessDeniedException"/>…)
    /// or the code's own exception (<c>FolderNotPermittedException</c>); quote <see cref="RequestId"/> to Timefiber support.
    /// Corra DBaaS answers RFC 9457 problems: their members are on <see cref="Type"/>, <see cref="Title"/>,
    /// <see cref="Detail"/>, <see cref="Errors"/>, <see cref="Retryable"/>, <see cref="RetryAfterSeconds"/> and
    /// <see cref="RequiredPermission"/>; the whole document is <see cref="Details"/>.
    /// </summary>
    public class CorraServiceException : CorraException
    {
        private static readonly IReadOnlyList<ProblemFieldError> NoErrors = new ProblemFieldError[0];

        /// <summary>Creates the exception.</summary>
        public CorraServiceException(string message, string errorCode, HttpStatusCode statusCode, string? requestId,
            JsonElement? details = null, Exception? innerException = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
            StatusCode = statusCode;
            RequestId = requestId;
            Details = details;
        }

        /// <summary>The stable error code, for example <c>VALIDATION_FAILED</c> (Corra DBaaS: snake_case, <c>quota_exceeded</c>).</summary>
        public string ErrorCode { get; }

        /// <summary>The HTTP status of the answer.</summary>
        public HttpStatusCode StatusCode { get; }

        /// <summary>The request ID Corra gave the call (<c>X-Request-Id</c> / <c>Corra-Request-Id</c>); quote it to support.</summary>
        public string? RequestId { get; private set; }

        /// <summary>The error's <c>details</c> object (Corra envelope), or the whole problem document (RFC 9457).</summary>
        public JsonElement? Details { get; }

        /// <summary>RFC 9457 <c>type</c>, for example <c>urn:corra:dbaas:problem:quota_exceeded</c>.</summary>
        public string? Type { get; private set; }

        /// <summary>RFC 9457 <c>title</c>: a short, stable summary of the problem type.</summary>
        public string? Title { get; private set; }

        /// <summary>RFC 9457 <c>detail</c> (also the exception's message).</summary>
        public string? Detail { get; private set; }

        /// <summary>RFC 9457 <c>instance</c>: the request path that produced the problem.</summary>
        public string? Instance { get; private set; }

        /// <summary>Field-level errors (<c>errors[]</c>); empty when there are none.</summary>
        public IReadOnlyList<ProblemFieldError> Errors { get; private set; } = NoErrors;

        /// <summary>The problem's <c>retryable</c>: whether repeating the same request later may succeed; <c>null</c> when not sent.</summary>
        public bool? Retryable { get; private set; }

        /// <summary>How long to wait before repeating (<c>retry_after_seconds</c>, else the <c>Retry-After</c> header); <c>null</c> when not sent.</summary>
        public int? RetryAfterSeconds { get; private set; }

        /// <summary>The permission the caller lacks (<c>required_permission</c>, on <c>permission_denied</c>).</summary>
        public string? RequiredPermission { get; private set; }

        /// <summary>The answer's request id, status, rate-limit and deprecation headers.</summary>
        public ResponseMetadata? ResponseMetadata { get; private set; }

        /// <summary>
        /// Whether the call may succeed if repeated: the problem's <c>retryable</c> when Corra sent it, else true for
        /// <c>429</c> and <c>5xx</c> answers.
        /// </summary>
        public bool IsRetryable => Retryable ?? ((int)StatusCode == 429 || (int)StatusCode >= 500);

        internal void Fill(ErrorInfo info, ResponseMetadata? metadata)
        {
            RequestId ??= info.RequestId;
            Type = info.Type;
            Title = info.Title;
            Detail = info.Detail;
            Instance = info.Instance;
            Errors = info.Errors ?? NoErrors;
            Retryable = info.Retryable;
            RetryAfterSeconds = info.RetryAfterSeconds;
            RequiredPermission = info.RequiredPermission;
            ResponseMetadata = metadata;
        }

        /// <inheritdoc />
        public override string ToString() => $"{GetType().FullName}: {ErrorCode} ({(int)StatusCode}) {Message} [request id {RequestId ?? "none"}]";
    }

    /// <summary>Validation: the request is not valid (HTTP 400, 413, 415, 422). <see cref="CorraServiceException.Details"/> / <see cref="CorraServiceException.Errors"/> say what.</summary>
    public class ValidationException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public ValidationException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Authentication: the token was refused (HTTP 401), for example <c>TOKEN_INVALID</c>, <c>TOKEN_EXPIRED</c> after the one renewal.</summary>
    public class AuthenticationException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public AuthenticationException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Payment required (HTTP 402): the plan or credits do not cover the call.</summary>
    public class PaymentRequiredException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public PaymentRequiredException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Access denied (HTTP 403): the access key's roles or scope do not allow this (<see cref="CorraServiceException.RequiredPermission"/>).</summary>
    public class AccessDeniedException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public AccessDeniedException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Resource not found (HTTP 404) or gone (410) in your organisation.</summary>
    public class ResourceNotFoundException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public ResourceNotFoundException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Conflict (HTTP 409, 412, 428): the resource's state does not allow this now.</summary>
    public class ConflictException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public ConflictException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Throttling (HTTP 429) after every retry, or with a Retry-After longer than the SDK waits (120 s): slow down.</summary>
    public class ThrottlingException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public ThrottlingException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>Service unavailable: a 5xx answer (for example <c>DOWNSTREAM_UNAVAILABLE</c>, <c>INTERNAL_ERROR</c>) after every retry.</summary>
    public class ServiceUnavailableException : CorraServiceException
    {
        /// <summary>Creates the exception.</summary>
        public ServiceUnavailableException(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details = null)
            : base(message, errorCode, statusCode, requestId, details) { }
    }

    /// <summary>The Corra account token endpoint refused the access key (RFC 6749 error, for example <c>invalid_client</c>).</summary>
    public class CorraAuthenticationException : AuthenticationException
    {
        /// <summary>Creates the exception.</summary>
        public CorraAuthenticationException(string message, string errorCode, HttpStatusCode statusCode, string? requestId)
            : base(message, errorCode, statusCode, requestId)
        {
        }
    }

    /// <summary>Builds the right exception type for an error code. Each service adds its own codes.</summary>
    public delegate CorraServiceException ServiceExceptionFactory(string message, string errorCode, HttpStatusCode statusCode, string? requestId, JsonElement? details);

    internal static class CommonExceptions
    {
        /// <summary>The category an HTTP status belongs to, the same in every Corra SDK; <c>null</c>: none.</summary>
        public static string? Category(int status)
        {
            switch (status)
            {
                case 400: case 413: case 415: case 422: return "Validation";
                case 401: return "Authentication";
                case 402: return "PaymentRequired";
                case 403: return "AccessDenied";
                case 404: case 410: return "ResourceNotFound";
                case 409: case 412: case 428: return "Conflict";
                case 429: return "Throttling";
                default: return status >= 500 && status < 600 ? "ServiceUnavailable" : null;
            }
        }

        /// <summary>The code's own exception when the service knows the code, else one of its HTTP status category.</summary>
        public static CorraServiceException Create(IReadOnlyDictionary<string, ServiceExceptionFactory>? serviceCodes,
            string message, string code, HttpStatusCode status, string? requestId, JsonElement? details)
        {
            if (serviceCodes != null && serviceCodes.TryGetValue(code, out var f)) return f(message, code, status, requestId, details);
            switch (Category((int)status))
            {
                case "Validation": return new ValidationException(message, code, status, requestId, details);
                case "Authentication": return new AuthenticationException(message, code, status, requestId, details);
                case "PaymentRequired": return new PaymentRequiredException(message, code, status, requestId, details);
                case "AccessDenied": return new AccessDeniedException(message, code, status, requestId, details);
                case "ResourceNotFound": return new ResourceNotFoundException(message, code, status, requestId, details);
                case "Conflict": return new ConflictException(message, code, status, requestId, details);
                case "Throttling": return new ThrottlingException(message, code, status, requestId, details);
                case "ServiceUnavailable": return new ServiceUnavailableException(message, code, status, requestId, details);
                default: return new CorraServiceException(message, code, status, requestId, details);
            }
        }
    }

    /// <summary>An error answer, read (the Corra envelope, an RFC 9457 problem, or FastAPI's <c>{detail}</c>).</summary>
    internal sealed class ErrorInfo
    {
        public string Code { get; set; } = "";
        public string Message { get; set; } = "";
        public string? RequestId { get; set; }
        public JsonElement? Details { get; set; }
        public string? Type { get; set; }
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public string? Instance { get; set; }
        public IReadOnlyList<ProblemFieldError>? Errors { get; set; }
        public bool? Retryable { get; set; }
        public int? RetryAfterSeconds { get; set; }
        public string? RequiredPermission { get; set; }
    }
}

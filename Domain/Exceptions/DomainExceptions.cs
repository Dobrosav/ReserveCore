using Microsoft.AspNetCore.Http;

namespace ReserveCore.Domain.Exceptions;

public abstract class DomainException(string title, string detail, int statusCode, string errorCode) : Exception(detail)
{
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public int StatusCode { get; } = statusCode;
    public string ErrorCode { get; } = errorCode;
}

public sealed class BadRequestDomainException(string detail, string errorCode = "invalid_request")
    : DomainException("Bad Request", detail, StatusCodes.Status400BadRequest, errorCode);

public sealed class UnauthorizedDomainException(string detail, string errorCode = "unauthorized")
    : DomainException("Unauthorized", detail, StatusCodes.Status401Unauthorized, errorCode);

public sealed class ForbiddenDomainException(string detail, string errorCode = "forbidden")
    : DomainException("Forbidden", detail, StatusCodes.Status403Forbidden, errorCode);

public sealed class NotFoundDomainException(string detail, string errorCode = "not_found")
    : DomainException("Not Found", detail, StatusCodes.Status404NotFound, errorCode);

public sealed class ConflictDomainException(string detail, string errorCode = "conflict")
    : DomainException("Conflict", detail, StatusCodes.Status409Conflict, errorCode);

public sealed class UnprocessableDomainException(string detail, string errorCode = "idempotency_key_mismatch")
    : DomainException("Unprocessable Entity", detail, StatusCodes.Status422UnprocessableEntity, errorCode);

namespace AiPos.Application.Common;

/// <summary>Business error that maps to an HTTP status and a readable message.</summary>
public class AppException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class BadRequestException(string message) : AppException(400, message);
public sealed class UnauthorizedException(string message) : AppException(401, message);
public sealed class ForbiddenException(string message) : AppException(403, message);
public sealed class NotFoundException(string entity, object id) : AppException(404, $"{entity} '{id}' was not found.");
public sealed class ConflictException(string message) : AppException(409, message);

/// <summary>Field-level validation errors (key → messages), returned as "errors" in the problem response.</summary>
public sealed class ValidationFailedException(IDictionary<string, string[]> errors)
    : AppException(400, "One or more fields are invalid.")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

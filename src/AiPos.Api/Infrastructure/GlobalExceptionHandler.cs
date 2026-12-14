using AiPos.Application.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Api.Infrastructure;

/// <summary>Turns exceptions into RFC 7807 problem responses.</summary>
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, IProblemDetailsService problemDetails)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            AppException app => (app.StatusCode, app.Message),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "This record was changed by someone else. Reload and try again."),
            DbUpdateException => (StatusCodes.Status409Conflict, "The change conflicts with existing data (duplicate code or record in use)."),
            _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred.")
        };

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception on {Path}", context.Request.Path);
        else
            logger.LogInformation("Request failed with {Status}: {Message}", status, exception.Message);

        var details = new ProblemDetails { Status = status, Title = title };
        if (exception is ValidationFailedException vf)
            details.Extensions["errors"] = vf.Errors;

        context.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = details
        });
    }
}

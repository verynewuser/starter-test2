using CardControl.Core.Domain.Errors;
using Microsoft.AspNetCore.Diagnostics;

namespace CardControl.Api.Errors;

/// <summary>Maps domain failures to RFC 9457 problem details with a machine-readable `code`. Unknown errors get a generic 500.</summary>
public sealed class GlobalExceptionHandler(IProblemDetailsService problems, ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        int status;
        string code;
        string detail;

        switch (exception)
        {
            case CardControlException e:
                (status, code, detail) = (ToStatus(e.Kind), e.Code, e.Message);
                if (e.Kind is ErrorKind.Unexpected or ErrorKind.DependencyUnavailable or ErrorKind.DependencyTimeout)
                    logger.LogWarning(e, "Request failed: {Code}", e.Code);
                break;

            case BadHttpRequestException:
                (status, code, detail) = (StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "The request is malformed.");
                break;

            case OperationCanceledException when context.RequestAborted.IsCancellationRequested:
                return true; // client went away; nothing to write

            default:
                // Log the exception for operators, but never echo it: it may carry internals.
                logger.LogError(exception, "Unhandled exception");
                (status, code, detail) = (StatusCodes.Status500InternalServerError, ErrorCodes.InternalError, "An unexpected error occurred.");
                break;
        }

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = null, // don't let the default writer include exception details
            ProblemDetails =
            {
                Status = status,
                Title = code,
                Detail = detail,
                Extensions = { ["code"] = code },
            },
        });
    }

    private static int ToStatus(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => StatusCodes.Status400BadRequest,
        ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
        ErrorKind.NotFound => StatusCodes.Status404NotFound,
        ErrorKind.Conflict => StatusCodes.Status409Conflict,
        ErrorKind.Unprocessable => StatusCodes.Status422UnprocessableEntity,
        ErrorKind.DependencyUnavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorKind.DependencyTimeout => StatusCodes.Status504GatewayTimeout,
        _ => StatusCodes.Status500InternalServerError,
    };
}

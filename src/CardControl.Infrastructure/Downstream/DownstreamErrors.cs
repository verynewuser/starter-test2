using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CardControl.Core.Domain.Errors;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace CardControl.Infrastructure.Downstream;

/// <summary>Turns downstream failures (RFC 9457 problem details with a `code`, 5xx, timeouts) into CardControlExceptions.</summary>
internal static class DownstreamErrors
{
    public static async Task<CardControlException> FromResponseAsync(
        HttpResponseMessage response, string dependency, ILogger logger, CancellationToken ct)
    {
        var code = await TryReadCodeAsync(response, ct);
        logger.LogWarning("{Dependency} returned {StatusCode} with code {Code}", dependency, (int)response.StatusCode, code ?? "(none)");

        return code switch
        {
            ErrorCodes.CardNotFound => new(ErrorKind.NotFound, code, "The card was not found."),
            ErrorCodes.CardAlreadyLocked => new(ErrorKind.Conflict, code, "The card is already locked."),
            ErrorCodes.CardNotLocked => new(ErrorKind.Conflict, code, "The card is not locked."),
            ErrorCodes.CardCancelled => new(ErrorKind.Unprocessable, code, "The card is cancelled; no changes are permitted."),
            ErrorCodes.InvalidPan => new(ErrorKind.Validation, code, "The card number is not valid."),
            _ when (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests =>
                Unavailable(dependency),
            // Anything else (e.g. 400 InvalidRequest on a value we already validated) is a bug on our side or a contract drift.
            _ => new(ErrorKind.Unexpected, ErrorCodes.InternalError, "An unexpected error occurred."),
        };
    }

    public static CardControlException? FromException(Exception ex, string dependency, ILogger logger, CancellationToken ct)
    {
        switch (ex)
        {
            case TimeoutRejectedException:
            case TaskCanceledException when !ct.IsCancellationRequested:
                logger.LogWarning("{Dependency} timed out", dependency);
                return new(ErrorKind.DependencyTimeout, ErrorCodes.DependencyTimeout, $"{dependency} timed out.", ex);
            case BrokenCircuitException:
            case HttpRequestException:
                logger.LogWarning("{Dependency} unavailable: {Reason}", dependency, ex.GetType().Name);
                return Unavailable(dependency, ex);
            case JsonException:
                logger.LogWarning("{Dependency} returned an unreadable response", dependency);
                return Unavailable(dependency, ex);
            default:
                return null;
        }
    }

    private static CardControlException Unavailable(string dependency, Exception? inner = null) =>
        new(ErrorKind.DependencyUnavailable, ErrorCodes.DependencyUnavailable, $"{dependency} is unavailable.", inner);

    private static async Task<string?> TryReadCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var doc = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}


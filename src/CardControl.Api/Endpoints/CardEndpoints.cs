using System.Security.Claims;
using CardControl.Api.Contracts;
using CardControl.Core.Domain;
using CardControl.Core.UseCases;
using Microsoft.AspNetCore.Mvc;

namespace CardControl.Api.Endpoints;

public static class CardEndpoints
{
    public const string InitiatingUserHeader = "X-Initiating-User";
    public const string WritePolicy = "CardControl.Write";

    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/cards").RequireAuthorization(WritePolicy);

        group.MapPost("/lock", (CardActionRequest? body, [FromHeader(Name = InitiatingUserHeader)] string? user,
                ClaimsPrincipal principal, ChangeCardLockHandler handler, ILogger<ChangeCardLockHandler> logger, CancellationToken ct) =>
            Change(CardAction.Lock, body, user, principal, handler, logger, ct));

        group.MapPost("/unlock", (CardActionRequest? body, [FromHeader(Name = InitiatingUserHeader)] string? user,
                ClaimsPrincipal principal, ChangeCardLockHandler handler, ILogger<ChangeCardLockHandler> logger, CancellationToken ct) =>
            Change(CardAction.Unlock, body, user, principal, handler, logger, ct));

        return app;
    }

    private static async Task<IResult> Change(
        CardAction action, CardActionRequest? body, string? user, ClaimsPrincipal principal,
        ChangeCardLockHandler handler, ILogger logger, CancellationToken ct)
    {
        // The channel recorded in the card platform's audit trail is the authenticated client (azp), not something the caller types.
        var channel = principal.FindFirstValue("azp") ?? principal.FindFirstValue("client_id") ?? "partner-api";

        var card = await handler.HandleAsync(
            new ChangeCardLockCommand(body?.EncryptedPan ?? "", body?.CorporateId ?? "", action, user ?? "", channel), ct);

        logger.LogInformation("Card {Action} succeeded for corporate {CorporateId} via {Channel}", action, card.CorporateId, channel);

        return Results.Ok(new CardResponse(card.MaskedPan, card.Status.ToString(), card.CorporateId!, card.UpdatedAt));
    }
}

using CardControl.Core.Abstractions;
using CardControl.Core.Domain;
using CardControl.Core.Domain.Errors;

namespace CardControl.Core.UseCases;

/// <summary>decrypt PAN -> check corporate is enabled -> tokenise -> fetch card -> check card's corporate -> lock/unlock.</summary>
public sealed class ChangeCardLockHandler(
    IPanDecryptor decryptor,
    ITokenisationService tokenisation,
    ICardPlatform cardPlatform,
    IEntitlementPolicy entitlement)
{
    public async Task<Card> HandleAsync(ChangeCardLockCommand command, CancellationToken ct)
    {
        // Validate everything cheap first, before touching key material or downstream systems.
        var corporateId = CorporateId.Parse(command.CorporateId);
        var initiatingUser = InitiatingUser.Parse(command.InitiatingUser);
        if (string.IsNullOrWhiteSpace(command.EncryptedPan))
            throw CardControlException.Validation("'encryptedPan' is required.", ErrorCodes.InvalidEncryptedPan);

        // Fail fast: the partner may only act for corporates it is enabled for.
        if (!entitlement.IsEnabled(corporateId))
            throw NotEntitled();

        var pan = decryptor.Decrypt(command.EncryptedPan);
        var cardToken = await tokenisation.TokeniseAsync(pan, ct);

        var card = await cardPlatform.GetCardAsync(cardToken, ct);

        // The corporateId comes from the partner's own records; the card's real owner is the source of truth.
        // A card with no corporate can never match, so it is refused too.
        if (card.CorporateId is null ||
            !string.Equals(card.CorporateId, corporateId.Value, StringComparison.Ordinal))
            throw NotEntitled();

        return await cardPlatform.ChangeLockAsync(cardToken, command.Action, initiatingUser, command.Channel, ct);
    }

    // One deliberately vague error for every entitlement failure, so it doesn't reveal which check failed.
    private static CardControlException NotEntitled() =>
        new(ErrorKind.Forbidden, ErrorCodes.NotEntitled, "The partner is not entitled to act on this card.");
}

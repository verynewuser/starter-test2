using CardControl.Core.Domain;

namespace CardControl.Core.Abstractions;

public interface IPanDecryptor
{
    /// <exception cref="Domain.Errors.CardControlException">The JWE is malformed, uses unexpected algorithms or can't be decrypted.</exception>
    Pan Decrypt(string compactJwe);
}

public interface ITokenisationService
{
    Task<CardToken> TokeniseAsync(Pan pan, CancellationToken ct);
}

public interface ICardPlatform
{
    Task<Card> GetCardAsync(CardToken cardToken, CancellationToken ct);

    /// <summary>Locks or unlocks the card; the platform records <paramref name="initiatingUser"/> in its audit trail.</summary>
    Task<Card> ChangeLockAsync(CardToken cardToken, CardAction action, InitiatingUser initiatingUser, string channel, CancellationToken ct);
}

public interface IEntitlementPolicy
{
    /// <summary>Whether the partner is enabled for this corporate.</summary>
    bool IsEnabled(CorporateId corporateId);
}

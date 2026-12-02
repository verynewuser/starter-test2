namespace CardControl.Core.Domain;

public enum CardStatus { Active, Locked, Cancelled }

public enum CardAction { Lock, Unlock }

/// <summary>A card as the card platform reports it. CorporateId can be null.</summary>
public sealed record Card(
    CardToken CardToken,
    string? CorporateId,
    string CardholderName,
    string MaskedPan,
    CardStatus Status,
    DateTimeOffset UpdatedAt);

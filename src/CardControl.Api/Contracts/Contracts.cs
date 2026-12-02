namespace CardControl.Api.Contracts;

/// <summary>Body of POST /cards/lock and /cards/unlock. The initiating user travels in the X-Initiating-User header.</summary>
public sealed record CardActionRequest(string? EncryptedPan, string? CorporateId)
{
    // Keep the (encrypted) PAN out of any accidental log line.
    public override string ToString() => nameof(CardActionRequest);
}

/// <summary>The card after the change. The PAN is never returned, only the masked form; the card token stays internal.</summary>
public sealed record CardResponse(string MaskedPan, string Status, string CorporateId, DateTimeOffset UpdatedAt);

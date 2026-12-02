using CardControl.Core.Domain;

namespace CardControl.Core.UseCases;

public sealed record ChangeCardLockCommand(
    string EncryptedPan,
    string CorporateId,
    CardAction Action,
    string InitiatingUser,
    string Channel)
{
    // Records print every member by default; keep the (encrypted) PAN out of any accidental log line.
    public override string ToString() => $"{nameof(ChangeCardLockCommand)} {{ Action = {Action}, CorporateId = {CorporateId} }}";
}

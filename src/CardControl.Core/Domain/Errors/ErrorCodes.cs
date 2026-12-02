namespace CardControl.Core.Domain.Errors;

/// <summary>Stable, machine-readable error codes returned to the partner.</summary>
public static class ErrorCodes
{
    public const string InvalidRequest = "InvalidRequest";
    public const string InvalidEncryptedPan = "InvalidEncryptedPan";
    public const string InvalidPan = "InvalidPan";
    public const string NotEntitled = "NotEntitled";
    public const string CardNotFound = "CardNotFound";
    public const string CardAlreadyLocked = "CardAlreadyLocked";
    public const string CardNotLocked = "CardNotLocked";
    public const string CardCancelled = "CardCancelled";
    public const string DependencyUnavailable = "DependencyUnavailable";
    public const string DependencyTimeout = "DependencyTimeout";
    public const string InternalError = "InternalError";
}

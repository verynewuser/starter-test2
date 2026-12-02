namespace CardControl.Core.Domain.Errors;

/// <summary>
/// A failure the API knows how to report. Messages must be safe to return to the partner:
/// never put a PAN, JWE or other sensitive value in them.
/// </summary>
public class CardControlException(ErrorKind kind, string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ErrorKind Kind { get; } = kind;
    public string Code { get; } = code;

    public static CardControlException Validation(string message, string code = ErrorCodes.InvalidRequest) =>
        new(ErrorKind.Validation, code, message);
}

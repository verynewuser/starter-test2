namespace CardControl.Core.Domain;

/// <summary>A primary account number. Never printable: ToString is redacted so it can't leak via logging.</summary>
public sealed class Pan
{
    private readonly string _digits;

    private Pan(string digits) => _digits = digits;

    public static Pan Parse(string? value)
    {
        var digits = value?.Trim();
        if (string.IsNullOrEmpty(digits) || digits.Length is < 12 or > 19 || !digits.All(char.IsAsciiDigit))
            throw Errors.CardControlException.Validation(
                "The decrypted card number is not a valid PAN.", Errors.ErrorCodes.InvalidPan);
        return new Pan(digits);
    }

    /// <summary>Only call this when handing the PAN to the tokenisation service.</summary>
    public string Reveal() => _digits;

    public override string ToString() => "[REDACTED PAN]";
}

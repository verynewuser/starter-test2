using System.Text.RegularExpressions;
using CardControl.Core.Domain.Errors;

namespace CardControl.Core.Domain;

public readonly partial record struct CardToken
{
    public string Value { get; }

    private CardToken(string value) => Value = value;

    public static CardToken Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || !Allowed().IsMatch(value))
            throw CardControlException.Validation("Invalid card token.");
        return new CardToken(value);
    }

    public override string ToString() => Value;

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex Allowed();
}

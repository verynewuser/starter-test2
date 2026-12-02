using System.Text.RegularExpressions;
using CardControl.Core.Domain.Errors;

namespace CardControl.Core.Domain;

public readonly partial record struct CorporateId
{
    public string Value { get; }

    private CorporateId(string value) => Value = value;

    public static CorporateId Parse(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 64 || !Allowed().IsMatch(trimmed))
            throw CardControlException.Validation("'corporateId' is required and must be alphanumeric (max 64 characters).");
        return new CorporateId(trimmed);
    }

    public override string ToString() => Value;

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex Allowed();
}

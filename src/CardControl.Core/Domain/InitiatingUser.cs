using CardControl.Core.Domain.Errors;

namespace CardControl.Core.Domain;

/// <summary>The person inside the partner platform who started the action (X-Initiating-User).</summary>
public readonly record struct InitiatingUser
{
    public const int MaxLength = 128;

    public string Value { get; }

    private InitiatingUser(string value) => Value = value;

    public static InitiatingUser Parse(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength || trimmed.Any(char.IsControl))
            throw CardControlException.Validation(
                $"The X-Initiating-User header is required (max {MaxLength} characters, no control characters).");
        return new InitiatingUser(trimmed);
    }

    public override string ToString() => Value;
}

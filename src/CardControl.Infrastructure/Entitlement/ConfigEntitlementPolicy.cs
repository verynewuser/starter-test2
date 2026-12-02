using CardControl.Core.Domain;
using CardControl.Core.Abstractions;
using Microsoft.Extensions.Options;

namespace CardControl.Infrastructure.Entitlement;

public sealed class EntitlementOptions
{
    public const string SectionName = "Entitlement";

    /// <summary>Corporates the partner is enabled for. This list is the bank API's responsibility, not the card platform's.</summary>
    public List<string> EnabledCorporateIds { get; set; } = [];
}

public sealed class ConfigEntitlementPolicy(IOptions<EntitlementOptions> options) : IEntitlementPolicy
{
    private readonly HashSet<string> _enabled = new(options.Value.EnabledCorporateIds, StringComparer.Ordinal);

    public bool IsEnabled(CorporateId corporateId) => _enabled.Contains(corporateId.Value);
}

using CardControl.Core.Abstractions;
using CardControl.Infrastructure.Crypto;
using CardControl.Infrastructure.Downstream;
using CardControl.Infrastructure.Entitlement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace CardControl.Infrastructure;

public sealed class DownstreamOptions
{
    public const string SectionName = "Downstream";

    public string TokenisationBaseUrl { get; set; } = "";
    public string CardPlatformBaseUrl { get; set; } = "";
    public int AttemptTimeoutSeconds { get; set; } = 3;
    public int TotalTimeoutSeconds { get; set; } = 10;
}

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<BankKeyOptions>().Bind(config.GetSection(BankKeyOptions.SectionName));
        services.AddOptions<EntitlementOptions>().Bind(config.GetSection(EntitlementOptions.SectionName));
        var downstream = config.GetSection(DownstreamOptions.SectionName).Get<DownstreamOptions>() ?? new();

        services.AddSingleton<IBankKeyProvider, BankKeyProvider>();
        services.AddSingleton<IPanDecryptor, JweDecryptor>();
        services.AddSingleton<IEntitlementPolicy, ConfigEntitlementPolicy>();

        var attempt = TimeSpan.FromSeconds(downstream.AttemptTimeoutSeconds);
        var total = TimeSpan.FromSeconds(downstream.TotalTimeoutSeconds);

        // Tokenising is idempotent (same PAN -> same token), so the standard retry policy is safe here.
        services.AddHttpClient<ITokenisationService, TokenisationClient>(c => c.BaseAddress = new Uri(downstream.TokenisationBaseUrl))
            .AddStandardResilienceHandler(o =>
            {
                o.AttemptTimeout.Timeout = attempt;
                o.TotalRequestTimeout.Timeout = total;
                o.CircuitBreaker.SamplingDuration = attempt * 2 + TimeSpan.FromSeconds(1);
            });

        // Lock/unlock are not retried: a retry after a lost response would turn a success into CardAlreadyLocked
        // and add duplicate entries to the audit trail. Reads are retried.
        services.AddHttpClient<ICardPlatform, CardPlatformClient>(c => c.BaseAddress = new Uri(downstream.CardPlatformBaseUrl))
            .AddStandardResilienceHandler(o =>
            {
                o.Retry.DisableFor(HttpMethod.Post);
                o.AttemptTimeout.Timeout = attempt;
                o.TotalRequestTimeout.Timeout = total;
                o.CircuitBreaker.SamplingDuration = attempt * 2 + TimeSpan.FromSeconds(1);
            });

        return services;
    }
}


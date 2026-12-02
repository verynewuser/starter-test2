using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using CardControl.Core.Abstractions;
using CardControl.Infrastructure.Downstream;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Boots the real API with: a test identity provider key (instead of the mock IdP), a freshly generated bank key pair
/// (written to a temp file, as in production config) and the in-memory <see cref="FakeDownstream"/>.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "http://localhost:5090";
    public const string Audience = "api://card-control";
    public const string BankKid = "bank-test-1";

    private readonly string _keyFile = Path.Combine(Path.GetTempPath(), $"cardcontrol-test-{Guid.NewGuid():N}.pem");

    public RSA BankKey { get; } = RSA.Create(2048);
    public RsaSecurityKey IdpSigningKey { get; } = new(RSA.Create(2048)) { KeyId = "idp-key-1" };
    public FakeDownstream Downstream { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        File.WriteAllText(_keyFile, BankKey.ExportPkcs8PrivateKeyPem());

        builder.UseEnvironment("Development");
        builder.UseSetting("Crypto:Keys:0:Kid", BankKid);
        builder.UseSetting("Crypto:Keys:0:PrivateKeyPath", _keyFile);
        builder.UseSetting("Downstream:TokenisationBaseUrl", $"http://{FakeDownstream.TokenisationHost}");
        builder.UseSetting("Downstream:CardPlatformBaseUrl", $"http://{FakeDownstream.CardPlatformHost}");
        builder.UseSetting("Entitlement:EnabledCorporateIds:0", "CORP-1001");
        builder.UseSetting("Entitlement:EnabledCorporateIds:1", "CORP-2002");

        builder.ConfigureLogging(l => l.AddProvider(Logs));

        builder.ConfigureServices(services =>
        {
            // Replace OIDC discovery with a fixed configuration holding the test IdP's public key.
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                var config = new OpenIdConnectConfiguration { Issuer = Issuer };
                config.SigningKeys.Add(IdpSigningKey);
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
            });

            // Route both typed clients to the in-memory downstream, keeping the real resilience pipeline but without waiting.
            services.AddHttpClient<ITokenisationService, TokenisationClient>().ConfigurePrimaryHttpMessageHandler(() => Downstream);
            services.AddHttpClient<ICardPlatform, CardPlatformClient>().ConfigurePrimaryHttpMessageHandler(() => Downstream);
            services.ConfigureAll<HttpStandardResilienceOptions>(o =>
            {
                o.Retry.MaxRetryAttempts = 1;
                o.Retry.Delay = TimeSpan.Zero;
                o.Retry.UseJitter = false;
                o.Retry.BackoffType = Polly.DelayBackoffType.Constant;
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        BankKey.Dispose();
        try { File.Delete(_keyFile); } catch (IOException) { }
    }
}

/// <summary>Collects every log line so tests can prove sensitive values never reach the logs.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines { get { lock (_lines) return [.. _lines]; } }

    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

    public void Dispose() { }

    private sealed class Capture(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{category}: {formatter(state, exception)}{(exception is null ? "" : " | " + exception)}";
            lock (owner._lines) owner._lines.Add(line);
        }
    }
}

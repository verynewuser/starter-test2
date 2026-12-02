using CardControl.Api.Endpoints;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace CardControl.Api.Auth;

public static class AuthenticationSetup
{
    public static IServiceCollection AddCardControlAuthentication(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Authentication");
        var authority = section["Authority"] ?? throw new InvalidOperationException("Authentication:Authority is required.");
        var audience = section["Audience"] ?? throw new InvalidOperationException("Authentication:Audience is required.");
        var role = section["RequiredRole"] ?? "CardControl.Write";

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // Signing keys and issuer come from the provider's discovery document / JWKS, so key rotation just works.
                options.Authority = authority;
                options.Audience = audience;
                // Plain HTTP is only acceptable for the local mock provider; a real authority must be HTTPS.
                options.RequireHttpsMetadata = !authority.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);
                options.MapInboundClaims = false; // keep "roles" / "azp" as issued

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    RoleClaimType = "roles",
                    NameClaimType = "sub",
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(CardEndpoints.WritePolicy, p => p.RequireAuthenticatedUser().RequireRole(role));

        return services;
    }
}

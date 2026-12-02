using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;

namespace CardControl.Api.IntegrationTests;

/// <summary>Issues access tokens shaped like the mock identity provider's (RS256, `roles`, `azp`).</summary>
public static class TestTokens
{
    public static string Create(
        ApiFactory factory,
        string[]? roles = null,
        string audience = ApiFactory.Audience,
        string issuer = ApiFactory.Issuer,
        string clientId = "partner-app",
        TimeSpan? lifetime = null,
        SecurityKey? signingKey = null)
    {
        var now = DateTime.UtcNow;
        var life = lifetime ?? TimeSpan.FromHours(1);
        // An already-expired token needs notBefore <= expires <= now.
        var notBefore = life < TimeSpan.Zero ? now + life - TimeSpan.FromMinutes(5) : now.AddMinutes(-1);

        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()), new("azp", clientId) };
        foreach (var role in roles ?? ["CardControl.Write"]) claims.Add(new Claim("roles", role));

        var token = new JwtSecurityToken(
            issuer, audience, claims, notBefore, now + life,
            new SigningCredentials(signingKey ?? factory.IdpSigningKey, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

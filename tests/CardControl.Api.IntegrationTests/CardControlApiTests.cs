using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CardControl.TestSupport;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;

namespace CardControl.Api.IntegrationTests;

public sealed class CardControlApiTests : IClassFixture<ApiFactory>
{
    private const string User = "jane.smith@acme.example";

    // Seed cards (see the starter README)
    private const string ActiveCorp1001 = "4111111111111111";
    private const string LockedCorp1001 = "4242424242424242";
    private const string ActiveCorp2002 = "4012888888881881";
    private const string CancelledCorp2002 = "4000056655665556";
    private const string ActiveCorp3003 = "4000002500003155";
    private const string ActiveNoCorporate = "4000000000003220";

    private readonly ApiFactory _factory;

    public CardControlApiTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.CardPlatformDown = false;
    }

    // ---------- happy paths ----------

    [Fact]
    public async Task Lock_succeeds_and_the_card_platform_audit_names_the_initiating_user_and_channel()
    {
        using var f = Fresh();
        var response = await Call(f, "lock", ActiveCorp1001, "CORP-1001");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Locked", body.GetProperty("status").GetString());
        Assert.Equal("411111******1111", body.GetProperty("maskedPan").GetString());
        Assert.Equal("CORP-1001", body.GetProperty("corporateId").GetString());

        var audit = Assert.Single(f.Downstream.Audit);
        Assert.Equal(("lock", "Success", User, "partner-app"), (audit.Action, audit.Outcome, audit.InitiatingUser, audit.Channel));
    }

    [Fact]
    public async Task Unlock_succeeds_for_a_locked_card_of_an_enabled_corporate()
    {
        using var f = Fresh();
        var response = await Call(f, "unlock", LockedCorp1001, "CORP-1001");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Active", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Equal("unlock", Assert.Single(f.Downstream.Audit).Action);
    }

    [Fact]
    public async Task Response_never_contains_the_pan_or_the_internal_card_token()
    {
        using var f = Fresh();
        var text = await (await Call(f, "lock", ActiveCorp2002, "CORP-2002")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(ActiveCorp2002, text);
        Assert.DoesNotContain("ctok_", text);
    }

    [Fact]
    public async Task Health_endpoint_is_anonymous()
    {
        using var f = Fresh();
        Assert.Equal(HttpStatusCode.OK, (await f.CreateClient().GetAsync("/healthz")).StatusCode);
    }

    // ---------- authentication & authorisation ----------

    [Fact]
    public async Task Missing_token_is_401_with_problem_details()
    {
        using var f = Fresh();
        var response = await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Unauthorized", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0, f.Downstream.Calls);
    }

    [Fact]
    public async Task Expired_token_is_401()
    {
        using var f = Fresh();
        var token = TestTokens.Create(f, lifetime: TimeSpan.FromMinutes(-10));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: token)).StatusCode);
        Assert.Equal(0, f.Downstream.Calls);
    }

    [Fact]
    public async Task Token_for_another_audience_is_401()
    {
        using var f = Fresh();
        var token = TestTokens.Create(f, audience: "api://other-api");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: token)).StatusCode);
    }

    [Fact]
    public async Task Token_from_another_issuer_is_401()
    {
        using var f = Fresh();
        var token = TestTokens.Create(f, issuer: "http://evil.example");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: token)).StatusCode);
    }

    [Fact]
    public async Task Token_signed_with_an_unknown_key_is_401()
    {
        using var f = Fresh();
        var rogue = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "idp-key-1" }; // same kid, wrong key
        var token = TestTokens.Create(f, signingKey: rogue);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: token)).StatusCode);
    }

    [Fact]
    public async Task Unsigned_token_is_401()
    {
        using var f = Fresh();
        var token = TestTokens.Create(f);
        var parts = token.Split('.');
        var header = Convert.ToBase64String("""{"alg":"none","typ":"JWT"}"""u8.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: $"{header}.{parts[1]}.")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("CardControl.Read")]
    public async Task Valid_token_without_the_write_role_is_403(string roleList)
    {
        using var f = Fresh();
        var roles = roleList.Length == 0 ? [] : roleList.Split(',');
        var token = TestTokens.Create(f, roles: roles, clientId: "partner-readonly");

        var response = await Call(f, "lock", ActiveCorp1001, "CORP-1001", token: token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, f.Downstream.Calls);
    }

    // ---------- entitlement ----------

    [Fact]
    public async Task Corporate_that_is_not_enabled_is_403_and_nothing_is_called_downstream()
    {
        using var f = Fresh();
        var response = await Call(f, "lock", ActiveCorp3003, "CORP-3003");

        await AssertProblem(response, HttpStatusCode.Forbidden, "NotEntitled");
        Assert.Equal(0, f.Downstream.Calls);
    }

    [Fact]
    public async Task Claiming_an_enabled_corporate_for_a_card_that_belongs_to_another_is_403_and_the_card_is_untouched()
    {
        using var f = Fresh();
        // Card is CORP-3003's; the partner says CORP-1001.
        var response = await Call(f, "lock", ActiveCorp3003, "CORP-1001");

        await AssertProblem(response, HttpStatusCode.Forbidden, "NotEntitled");
        Assert.Equal(0, f.Downstream.LockCalls);
        Assert.Empty(f.Downstream.Audit);
    }

    [Fact]
    public async Task Claiming_one_enabled_corporate_for_a_card_of_the_other_enabled_corporate_is_403()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", ActiveCorp2002, "CORP-1001"), HttpStatusCode.Forbidden, "NotEntitled");
        Assert.Equal(0, f.Downstream.LockCalls);
    }

    [Fact]
    public async Task Card_with_no_corporate_is_403()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", ActiveNoCorporate, "CORP-1001"), HttpStatusCode.Forbidden, "NotEntitled");
        Assert.Equal(0, f.Downstream.LockCalls);
    }

    // ---------- request validation ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_initiating_user_is_400_and_nothing_is_called_downstream(string? user)
    {
        using var f = Fresh();
        var response = await Call(f, "lock", ActiveCorp1001, "CORP-1001", user: user);

        await AssertProblem(response, HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.Equal(0, f.Downstream.Calls);
    }

    [Fact]
    public async Task Initiating_user_longer_than_128_characters_is_400()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", ActiveCorp1001, "CORP-1001", user: new string('x', 129)), HttpStatusCode.BadRequest, "InvalidRequest");
    }

    [Theory]
    [InlineData("not-a-jwe")]
    [InlineData("a.b.c.d.e")]
    public async Task Garbage_instead_of_a_jwe_is_400(string jwe)
    {
        using var f = Fresh();
        await AssertProblem(await Send(f, "lock", jwe, "CORP-1001"), HttpStatusCode.BadRequest, "InvalidEncryptedPan");
        Assert.Equal(0, f.Downstream.Calls);
    }

    [Fact]
    public async Task Jwe_encrypted_to_a_different_key_is_400()
    {
        using var f = Fresh();
        using var other = RSA.Create(2048);
        var jwe = TestJwe.Encrypt(ActiveCorp1001, other, ApiFactory.BankKid);
        await AssertProblem(await Send(f, "lock", jwe, "CORP-1001"), HttpStatusCode.BadRequest, "InvalidEncryptedPan");
    }

    [Fact]
    public async Task Jwe_using_the_wrong_algorithm_is_400()
    {
        using var f = Fresh();
        var jwe = TestJwe.Encrypt(ActiveCorp1001, f.BankKey, ApiFactory.BankKid, alg: "RSA-OAEP");
        await AssertProblem(await Send(f, "lock", jwe, "CORP-1001"), HttpStatusCode.BadRequest, "InvalidEncryptedPan");
    }

    [Fact]
    public async Task Pan_that_fails_the_luhn_check_is_400_InvalidPan()
    {
        using var f = Fresh();
        var response = await Call(f, "lock", "4111111111111112", "CORP-1001");

        await AssertProblem(response, HttpStatusCode.BadRequest, "InvalidPan");
        Assert.DoesNotContain("4111111111111112", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("corp 1001")]
    public async Task Malformed_corporate_id_is_400(string corporate)
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", ActiveCorp1001, corporate), HttpStatusCode.BadRequest, "InvalidRequest");
    }

    [Fact]
    public async Task Malformed_json_body_is_400()
    {
        using var f = Fresh();
        var client = Authed(f);
        client.DefaultRequestHeaders.Add("X-Initiating-User", User);
        var response = await client.PostAsync("/cards/lock", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        await AssertProblem(response, HttpStatusCode.BadRequest, "InvalidRequest");
    }

    // ---------- downstream outcomes ----------

    [Fact]
    public async Task Locking_a_locked_card_is_409_CardAlreadyLocked_and_the_attempt_is_still_audited()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", LockedCorp1001, "CORP-1001"), HttpStatusCode.Conflict, "CardAlreadyLocked");
        Assert.Equal("CardAlreadyLocked", Assert.Single(f.Downstream.Audit).Outcome);
    }

    [Fact]
    public async Task Unlocking_an_active_card_is_409_CardNotLocked()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "unlock", ActiveCorp1001, "CORP-1001"), HttpStatusCode.Conflict, "CardNotLocked");
    }

    [Fact]
    public async Task Cancelled_card_is_422()
    {
        using var f = Fresh();
        await AssertProblem(await Call(f, "lock", CancelledCorp2002, "CORP-2002"), HttpStatusCode.UnprocessableEntity, "CardCancelled");
    }

    [Fact]
    public async Task Unknown_card_is_404()
    {
        using var f = Fresh();
        // Luhn-valid but not in the card platform's seed data.
        await AssertProblem(await Call(f, "lock", "4000000000000002", "CORP-1001"), HttpStatusCode.NotFound, "CardNotFound");
    }

    [Fact]
    public async Task Card_platform_outage_is_503_and_lock_is_not_retried()
    {
        using var f = Fresh();
        f.Downstream.CardPlatformDown = true;

        await AssertProblem(await Call(f, "lock", ActiveCorp1001, "CORP-1001"), HttpStatusCode.ServiceUnavailable, "DependencyUnavailable");

        // The read (GET) is retried once under the test policy; the POST never is, so no duplicate lock/audit entries.
        Assert.Equal(0, f.Downstream.LockCalls);
        Assert.Equal(2, f.Downstream.Requests.Count(r => r.StartsWith("GET")));
    }

    // ---------- confidentiality ----------

    [Fact]
    public async Task Neither_the_pan_nor_the_jwe_ever_reaches_the_logs()
    {
        using var f = Fresh();
        var secrets = new List<string>();

        async Task Run(string action, string pan, string corporate)
        {
            var jwe = TestJwe.Encrypt(pan, f.BankKey, ApiFactory.BankKid);
            secrets.Add(pan);
            secrets.Add(jwe);
            await Send(f, action, jwe, corporate);
        }

        await Run("lock", ActiveCorp1001, "CORP-1001");           // success
        await Run("lock", ActiveCorp1001, "CORP-1001");           // 409
        await Run("lock", ActiveCorp3003, "CORP-3003");           // 403
        await Run("lock", "4111111111111112", "CORP-1001");       // 400 InvalidPan from tokeniser
        await Run("lock", CancelledCorp2002, "CORP-2002");        // 422
        f.Downstream.CardPlatformDown = true;
        await Run("lock", ActiveCorp2002, "CORP-2002");           // 503

        var logs = string.Join('\n', f.Logs.Lines);
        Assert.NotEmpty(logs); // we really did capture something
        foreach (var secret in secrets) Assert.DoesNotContain(secret, logs);
    }

    // ---------- helpers ----------

    private ApiFactory Fresh() => new();

    private static HttpClient Authed(ApiFactory f, string? token = "default")
    {
        var client = f.CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token == "default" ? TestTokens.Create(f) : token);
        return client;
    }

    private static Task<HttpResponseMessage> Call(
        ApiFactory f, string action, string pan, string corporate, string? user = User, string? token = "default") =>
        Send(f, action, TestJwe.Encrypt(pan, f.BankKey, ApiFactory.BankKid), corporate, user, token);

    private static Task<HttpResponseMessage> Send(
        ApiFactory f, string action, string encryptedPan, string corporate, string? user = User, string? token = "default")
    {
        var client = Authed(f, token);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/cards/{action}")
        {
            Content = JsonContent.Create(new { encryptedPan, corporateId = corporate }),
        };
        if (user is not null) request.Headers.TryAddWithoutValidation("X-Initiating-User", user);
        return client.SendAsync(request);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Contains("json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
    }
}

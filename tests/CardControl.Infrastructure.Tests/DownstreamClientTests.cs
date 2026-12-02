using System.Net;
using System.Text;
using CardControl.Core.Domain;
using CardControl.Core.Domain.Errors;
using CardControl.Infrastructure.Downstream;
using Microsoft.Extensions.Logging.Abstractions;

namespace CardControl.Infrastructure.Tests;

public class DownstreamClientTests
{
    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) =>
        new(new StubHandler(respond)) { BaseAddress = new Uri("http://downstream.test") };

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/problem+json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) =>
        Json(status, $$"""{"title":"{{code}}","status":{{(int)status}},"code":"{{code}}"}""");

    private const string CardJson = """
        {"cardToken":"ctok_abc","corporateId":"CORP-1001","cardholderName":"A","maskedPan":"411111******1111","status":"Locked","updatedAt":"2026-01-01T00:00:00+00:00"}
        """;

    // ---- tokenisation ----

    [Fact]
    public async Task Tokenise_returns_the_card_token()
    {
        string? body = null;
        var sut = new TokenisationClient(Client(async r => { body = await r.Content!.ReadAsStringAsync(); return Json(HttpStatusCode.OK, """{"cardToken":"ctok_abc"}"""); }),
            NullLogger<TokenisationClient>.Instance);

        var token = await sut.TokeniseAsync(Pan.Parse("4111111111111111"), default);

        Assert.Equal("ctok_abc", token.Value);
        Assert.Contains("4111111111111111", body); // the tokeniser is the one service that must receive it
    }

    [Fact]
    public async Task Tokenise_maps_InvalidPan_to_a_validation_error_that_does_not_contain_the_pan()
    {
        var sut = new TokenisationClient(Client(_ => Task.FromResult(Problem(HttpStatusCode.BadRequest, "InvalidPan"))), NullLogger<TokenisationClient>.Instance);

        var ex = await Assert.ThrowsAsync<CardControlException>(() => sut.TokeniseAsync(Pan.Parse("4111111111111112"), default));

        Assert.Equal((ErrorKind.Validation, ErrorCodes.InvalidPan), (ex.Kind, ex.Code));
        Assert.DoesNotContain("4111111111111112", ex.Message);
    }

    // ---- card platform ----

    [Fact]
    public async Task GetCard_parses_the_card_including_a_null_corporate()
    {
        var sut = Platform(_ => Task.FromResult(Json(HttpStatusCode.OK, CardJson.Replace("\"CORP-1001\"", "null"))));
        var card = await sut.GetCardAsync(CardToken.Parse("ctok_abc"), default);
        Assert.Null(card.CorporateId);
        Assert.Equal(CardStatus.Locked, card.Status);
    }

    [Fact]
    public async Task Lock_sends_initiating_user_and_channel_to_the_lock_endpoint()
    {
        HttpRequestMessage? request = null;
        string? body = null;
        var sut = Platform(async r => { request = r; body = await r.Content!.ReadAsStringAsync(); return Json(HttpStatusCode.OK, CardJson); });

        await sut.ChangeLockAsync(CardToken.Parse("ctok_abc"), CardAction.Lock, InitiatingUser.Parse("jane@acme.example"), "partner-app", default);

        Assert.Equal("/cards/ctok_abc/lock", request!.RequestUri!.AbsolutePath);
        Assert.Contains("\"initiatingUser\":\"jane@acme.example\"", body);
        Assert.Contains("\"channel\":\"partner-app\"", body);
    }

    [Fact]
    public async Task Unlock_uses_the_unlock_endpoint()
    {
        string? path = null;
        var sut = Platform(r => { path = r.RequestUri!.AbsolutePath; return Task.FromResult(Json(HttpStatusCode.OK, CardJson)); });
        await sut.ChangeLockAsync(CardToken.Parse("ctok_abc"), CardAction.Unlock, InitiatingUser.Parse("u"), "c", default);
        Assert.Equal("/cards/ctok_abc/unlock", path);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "CardNotFound", ErrorKind.NotFound)]
    [InlineData(HttpStatusCode.Conflict, "CardAlreadyLocked", ErrorKind.Conflict)]
    [InlineData(HttpStatusCode.Conflict, "CardNotLocked", ErrorKind.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "CardCancelled", ErrorKind.Unprocessable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable", ErrorKind.DependencyUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, "InvalidRequest", ErrorKind.Unexpected)]
    public async Task Platform_error_codes_are_mapped(HttpStatusCode status, string code, ErrorKind kind)
    {
        var sut = Platform(_ => Task.FromResult(Problem(status, code)));

        var ex = await Assert.ThrowsAsync<CardControlException>(
            () => sut.ChangeLockAsync(CardToken.Parse("ctok_abc"), CardAction.Lock, InitiatingUser.Parse("u"), "c", default));

        Assert.Equal(kind, ex.Kind);
    }

    [Fact]
    public async Task A_5xx_without_a_problem_body_is_still_unavailable()
    {
        var sut = Platform(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var ex = await Assert.ThrowsAsync<CardControlException>(() => sut.GetCardAsync(CardToken.Parse("ctok_abc"), default));
        Assert.Equal(ErrorKind.DependencyUnavailable, ex.Kind);
    }

    [Fact]
    public async Task Connection_failures_are_unavailable()
    {
        var sut = Platform(_ => throw new HttpRequestException("boom"));
        var ex = await Assert.ThrowsAsync<CardControlException>(() => sut.GetCardAsync(CardToken.Parse("ctok_abc"), default));
        Assert.Equal(ErrorKind.DependencyUnavailable, ex.Kind);
    }

    [Fact]
    public async Task Timeouts_are_reported_as_gateway_timeouts_but_caller_cancellation_is_not_swallowed()
    {
        var timing = Platform(_ => throw new TaskCanceledException("timed out"));
        var ex = await Assert.ThrowsAsync<CardControlException>(() => timing.GetCardAsync(CardToken.Parse("ctok_abc"), default));
        Assert.Equal(ErrorKind.DependencyTimeout, ex.Kind);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var cancelled = Platform(_ => throw new TaskCanceledException());
        await Assert.ThrowsAsync<TaskCanceledException>(() => cancelled.GetCardAsync(CardToken.Parse("ctok_abc"), cts.Token));
    }

    [Fact]
    public async Task Unreadable_success_body_is_unavailable_not_a_crash()
    {
        var sut = Platform(_ => Task.FromResult(Json(HttpStatusCode.OK, "<html>")));
        var ex = await Assert.ThrowsAsync<CardControlException>(() => sut.GetCardAsync(CardToken.Parse("ctok_abc"), default));
        Assert.Equal(ErrorKind.DependencyUnavailable, ex.Kind);
    }

    private static CardPlatformClient Platform(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) =>
        new(Client(respond), NullLogger<CardPlatformClient>.Instance);

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
    }
}

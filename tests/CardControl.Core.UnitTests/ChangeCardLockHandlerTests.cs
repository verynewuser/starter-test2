using CardControl.Core.Abstractions;
using CardControl.Core.Domain;
using CardControl.Core.Domain.Errors;
using CardControl.Core.UseCases;

namespace CardControl.Core.UnitTests;

public class ChangeCardLockHandlerTests
{
    private const string Jwe = "header.key.iv.cipher.tag";

    private static ChangeCardLockCommand Command(
        string corporate = "CORP-1001", CardAction action = CardAction.Lock, string user = "jane.smith@acme.example", string jwe = Jwe) =>
        new(jwe, corporate, action, user, "partner-app");

    [Fact]
    public async Task Lock_runs_the_full_flow_and_passes_initiating_user_and_channel()
    {
        var f = new Fixture(cardCorporate: "CORP-1001");

        var result = await f.Handler.HandleAsync(Command(), default);

        Assert.Equal(CardStatus.Locked, result.Status);
        Assert.Equal(["decrypt", "tokenise", "get", "change"], f.Calls);
        Assert.Equal((CardAction.Lock, "jane.smith@acme.example", "partner-app"), f.Platform.LastChange);
    }

    [Fact]
    public async Task Unlock_is_forwarded_as_unlock()
    {
        var f = new Fixture(cardCorporate: "CORP-2002");
        await f.Handler.HandleAsync(Command("CORP-2002", CardAction.Unlock), default);
        Assert.Equal(CardAction.Unlock, f.Platform.LastChange.Action);
    }

    [Fact]
    public async Task Initiating_user_is_trimmed()
    {
        var f = new Fixture(cardCorporate: "CORP-1001");
        await f.Handler.HandleAsync(Command(user: "  jane  "), default);
        Assert.Equal("jane", f.Platform.LastChange.User);
    }

    [Fact]
    public async Task Corporate_not_enabled_is_refused_before_any_decryption_or_downstream_call()
    {
        var f = new Fixture(cardCorporate: "CORP-3003");

        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command("CORP-3003"), default));

        Assert.Equal((ErrorKind.Forbidden, ErrorCodes.NotEntitled), (ex.Kind, ex.Code));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Card_belonging_to_another_corporate_is_refused_and_not_changed()
    {
        // The partner claims CORP-1001 (enabled), but the card actually belongs to CORP-3003.
        var f = new Fixture(cardCorporate: "CORP-3003");

        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command("CORP-1001"), default));

        Assert.Equal(ErrorCodes.NotEntitled, ex.Code);
        Assert.DoesNotContain("change", f.Calls);
    }

    [Fact]
    public async Task Card_with_no_corporate_is_refused_and_not_changed()
    {
        var f = new Fixture(cardCorporate: null);

        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command("CORP-1001"), default));

        Assert.Equal(ErrorCodes.NotEntitled, ex.Code);
        Assert.DoesNotContain("change", f.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_initiating_user_is_a_validation_error_with_no_downstream_calls(string user)
    {
        var f = new Fixture(cardCorporate: "CORP-1001");

        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command(user: user), default));

        Assert.Equal(ErrorKind.Validation, ex.Kind);
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Initiating_user_over_128_characters_is_rejected()
    {
        var f = new Fixture(cardCorporate: "CORP-1001");
        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command(user: new string('a', 129)), default));
        Assert.Equal(ErrorKind.Validation, ex.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("corp 1001")]
    [InlineData("CORP/../x")]
    public async Task Malformed_corporate_id_is_a_validation_error(string corporate)
    {
        var f = new Fixture(cardCorporate: "CORP-1001");
        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command(corporate), default));
        Assert.Equal(ErrorKind.Validation, ex.Kind);
    }

    [Fact]
    public async Task Missing_encrypted_pan_is_a_validation_error()
    {
        var f = new Fixture(cardCorporate: "CORP-1001");
        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command(jwe: ""), default));
        Assert.Equal(ErrorCodes.InvalidEncryptedPan, ex.Code);
    }

    [Fact]
    public async Task Downstream_failures_propagate_unchanged()
    {
        var f = new Fixture(cardCorporate: "CORP-1001") { ChangeFailure = new CardControlException(ErrorKind.Conflict, ErrorCodes.CardAlreadyLocked, "x") };
        var ex = await Assert.ThrowsAsync<CardControlException>(() => f.Handler.HandleAsync(Command(), default));
        Assert.Equal(ErrorCodes.CardAlreadyLocked, ex.Code);
    }

    // ---- value objects / redaction ----

    [Fact]
    public void Pan_and_command_never_print_sensitive_values()
    {
        var pan = Pan.Parse("4111111111111111");
        Assert.DoesNotContain("4111", pan.ToString());
        Assert.DoesNotContain("4111", $"{pan}");
        Assert.DoesNotContain(Jwe, Command().ToString());
    }

    [Theory]
    [InlineData("12345678901")]       // too short
    [InlineData("12345678901234567890")] // too long
    [InlineData("4111-1111-1111-1111")]
    [InlineData("")]
    [InlineData(null)]
    public void Pan_rejects_malformed_values_without_echoing_them(string? value)
    {
        var ex = Assert.Throws<CardControlException>(() => Pan.Parse(value));
        Assert.Equal(ErrorCodes.InvalidPan, ex.Code);
        if (!string.IsNullOrEmpty(value)) Assert.DoesNotContain(value, ex.Message);
    }

    private sealed class Fixture
    {
        public List<string> Calls { get; } = [];
        public FakePlatform Platform { get; }
        public CardControlException? ChangeFailure { get => Platform.Failure; set => Platform.Failure = value; }
        public ChangeCardLockHandler Handler { get; }

        public Fixture(string? cardCorporate)
        {
            Platform = new FakePlatform(Calls, cardCorporate);
            Handler = new ChangeCardLockHandler(new FakeDecryptor(Calls), new FakeTokenisation(Calls), Platform, new FakeEntitlement());
        }
    }

    private sealed class FakeDecryptor(List<string> calls) : IPanDecryptor
    {
        public Pan Decrypt(string compactJwe) { calls.Add("decrypt"); return Pan.Parse("4111111111111111"); }
    }

    private sealed class FakeTokenisation(List<string> calls) : ITokenisationService
    {
        public Task<CardToken> TokeniseAsync(Pan pan, CancellationToken ct) { calls.Add("tokenise"); return Task.FromResult(CardToken.Parse("ctok_abc")); }
    }

    private sealed class FakeEntitlement : IEntitlementPolicy
    {
        public bool IsEnabled(CorporateId id) => id.Value is "CORP-1001" or "CORP-2002";
    }

    private sealed class FakePlatform(List<string> calls, string? corporate) : ICardPlatform
    {
        public CardControlException? Failure { get; set; }
        public (CardAction Action, string User, string Channel) LastChange { get; private set; }

        public Task<Card> GetCardAsync(CardToken token, CancellationToken ct)
        {
            calls.Add("get");
            return Task.FromResult(new Card(token, corporate, "Test", "411111******1111", CardStatus.Active, DateTimeOffset.UnixEpoch));
        }

        public Task<Card> ChangeLockAsync(CardToken token, CardAction action, InitiatingUser user, string channel, CancellationToken ct)
        {
            calls.Add("change");
            if (Failure is not null) throw Failure;
            LastChange = (action, user.Value, channel);
            var status = action == CardAction.Lock ? CardStatus.Locked : CardStatus.Active;
            return Task.FromResult(new Card(token, corporate, "Test", "411111******1111", status, DateTimeOffset.UnixEpoch));
        }
    }
}

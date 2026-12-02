using System.Net;
using System.Text;
using System.Text.Json;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// In-memory stand-in for the tokenisation stub and card platform stub (same seed data, same problem+json `code`s),
/// so the API's tests don't depend on running processes. Records every call.
/// </summary>
public sealed class FakeDownstream : HttpMessageHandler
{
    public const string TokenisationHost = "tokenisation.test";
    public const string CardPlatformHost = "cardplatform.test";

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _tokenByPan = new()
    {
        ["4111111111111111"] = "ctok_8f3a1c2e9b7d4a01",
        ["4242424242424242"] = "ctok_2b9e7f4c1a6d3e02",
        ["4012888888881881"] = "ctok_5d1c8a3f7e2b9c03",
        ["4000056655665556"] = "ctok_9e4b2d7a1c8f5e04",
        ["4000002500003155"] = "ctok_3a7f9c1e5b2d8a05",
        ["4000000000003220"] = "ctok_7c2e5a9f3d1b6c06",
    };
    private readonly Dictionary<string, Card> _cards = new()
    {
        ["ctok_8f3a1c2e9b7d4a01"] = new("CORP-1001", "411111******1111", "Active"),
        ["ctok_2b9e7f4c1a6d3e02"] = new("CORP-1001", "424242******4242", "Locked"),
        ["ctok_5d1c8a3f7e2b9c03"] = new("CORP-2002", "401288******1881", "Active"),
        ["ctok_9e4b2d7a1c8f5e04"] = new("CORP-2002", "400005******5556", "Cancelled"),
        ["ctok_3a7f9c1e5b2d8a05"] = new("CORP-3003", "400000******3155", "Active"),
        ["ctok_7c2e5a9f3d1b6c06"] = new(null, "400000******3220", "Active"),
    };

    public List<string> Requests { get; } = [];
    public List<AuditEntry> Audit { get; } = [];
    /// <summary>When set, every card platform call returns this status with a ServiceUnavailable problem.</summary>
    public bool CardPlatformDown { get; set; }

    public int LockCalls { get { lock (_gate) return Requests.Count(r => r.Contains("/lock") || r.Contains("/unlock")); } }
    public int Calls { get { lock (_gate) return Requests.Count; } }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        lock (_gate)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.Host}{request.RequestUri.AbsolutePath}");
            return request.RequestUri.Host switch
            {
                TokenisationHost => Tokenise(body),
                CardPlatformHost => CardPlatformDown ? Problem(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable") : CardPlatform(request, body),
                _ => throw new InvalidOperationException($"Unexpected host {request.RequestUri.Host}"),
            };
        }
    }

    private HttpResponseMessage Tokenise(string body)
    {
        var pan = JsonDocument.Parse(body).RootElement.GetProperty("pan").GetString()!;
        if (pan.Length is < 12 or > 19 || !pan.All(char.IsAsciiDigit) || !Luhn(pan))
            return Problem(HttpStatusCode.BadRequest, "InvalidPan");
        if (!_tokenByPan.TryGetValue(pan, out var token))
            _tokenByPan[pan] = token = "ctok_" + Guid.NewGuid().ToString("N")[..16];
        return Json(HttpStatusCode.OK, new { cardToken = token });
    }

    private HttpResponseMessage CardPlatform(HttpRequestMessage request, string body)
    {
        var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        var token = segments[1];
        if (!_cards.TryGetValue(token, out var card)) return Problem(HttpStatusCode.NotFound, "CardNotFound");
        if (request.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, card.ToDto(token));

        var action = segments[2];
        var doc = JsonDocument.Parse(body).RootElement;
        var user = doc.GetProperty("initiatingUser").GetString()!;
        var channel = doc.TryGetProperty("channel", out var ch) ? ch.GetString() : null;

        var (outcome, response) = (card.Status, action) switch
        {
            ("Cancelled", _) => ("CardCancelled", Problem(HttpStatusCode.UnprocessableEntity, "CardCancelled")),
            ("Locked", "lock") => ("CardAlreadyLocked", Problem(HttpStatusCode.Conflict, "CardAlreadyLocked")),
            ("Active", "unlock") => ("CardNotLocked", Problem(HttpStatusCode.Conflict, "CardNotLocked")),
            _ => ("Success", null),
        };
        if (response is null)
        {
            card = _cards[token] = card with { Status = action == "lock" ? "Locked" : "Active" };
            response = Json(HttpStatusCode.OK, card.ToDto(token));
        }
        Audit.Add(new AuditEntry(token, action, outcome, user, channel));
        return response;
    }

    private static bool Luhn(string digits)
    {
        var sum = 0;
        for (int i = digits.Length - 1, alt = 0; i >= 0; i--, alt ^= 1)
        {
            var d = digits[i] - '0';
            if (alt == 1 && (d *= 2) > 9) d -= 9;
            sum += d;
        }
        return sum % 10 == 0;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object value) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(new { title = code, status = (int)status, code }), Encoding.UTF8, "application/problem+json") };

    private sealed record Card(string? CorporateId, string MaskedPan, string Status)
    {
        public object ToDto(string token) => new
        {
            cardToken = token, corporateId = CorporateId, cardholderName = "Test Holder", maskedPan = MaskedPan, status = Status,
            updatedAt = DateTimeOffset.UnixEpoch,
        };
    }

    public sealed record AuditEntry(string CardToken, string Action, string Outcome, string InitiatingUser, string? Channel);
}

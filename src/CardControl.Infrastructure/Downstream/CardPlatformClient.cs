using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CardControl.Core.Abstractions;
using CardControl.Core.Domain;
using Microsoft.Extensions.Logging;

namespace CardControl.Infrastructure.Downstream;

public sealed class CardPlatformClient(HttpClient http, ILogger<CardPlatformClient> logger) : ICardPlatform
{
    private const string Name = "Card platform";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<Card> GetCardAsync(CardToken cardToken, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"/cards/{cardToken.Value}", ct);
            return await ReadCardAsync(response, ct);
        }
        catch (Exception ex) when (DownstreamErrors.FromException(ex, Name, logger, ct) is { } mapped)
        {
            throw mapped;
        }
    }

    public async Task<Card> ChangeLockAsync(
        CardToken cardToken, CardAction action, InitiatingUser initiatingUser, string channel, CancellationToken ct)
    {
        try
        {
            var path = $"/cards/{cardToken.Value}/{(action == CardAction.Lock ? "lock" : "unlock")}";
            using var response = await http.PostAsJsonAsync(path, new ChangeRequest(initiatingUser.Value, channel), Json, ct);
            return await ReadCardAsync(response, ct);
        }
        catch (Exception ex) when (DownstreamErrors.FromException(ex, Name, logger, ct) is { } mapped)
        {
            throw mapped;
        }
    }

    private async Task<Card> ReadCardAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw await DownstreamErrors.FromResponseAsync(response, Name, logger, ct);

        var dto = await response.Content.ReadFromJsonAsync<CardDto>(Json, ct)
                  ?? throw new JsonException("Empty card response.");
        return new Card(CardToken.Parse(dto.CardToken), dto.CorporateId, dto.CardholderName, dto.MaskedPan, dto.Status, dto.UpdatedAt);
    }

    private sealed record ChangeRequest(string InitiatingUser, string Channel);

    private sealed record CardDto(
        string CardToken, string? CorporateId, string CardholderName, string MaskedPan, CardStatus Status, DateTimeOffset UpdatedAt);
}

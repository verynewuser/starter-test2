using System.Net.Http.Json;
using CardControl.Core.Abstractions;
using CardControl.Core.Domain;
using Microsoft.Extensions.Logging;

namespace CardControl.Infrastructure.Downstream;

public sealed class TokenisationClient(HttpClient http, ILogger<TokenisationClient> logger) : ITokenisationService
{
    private const string Name = "Tokenisation service";

    public async Task<CardToken> TokeniseAsync(Pan pan, CancellationToken ct)
    {
        try
        {
            // The PAN only ever travels in this body, over the (mesh-secured) hop to the tokeniser. Nothing here logs it.
            using var response = await http.PostAsJsonAsync("/tokens", new TokeniseRequest(pan.Reveal()), ct);
            if (!response.IsSuccessStatusCode)
                throw await DownstreamErrors.FromResponseAsync(response, Name, logger, ct);

            var body = await response.Content.ReadFromJsonAsync<TokeniseResponse>(ct);
            return CardToken.Parse(body?.CardToken);
        }
        catch (Exception ex) when (DownstreamErrors.FromException(ex, Name, logger, ct) is { } mapped)
        {
            throw mapped;
        }
    }

    private sealed record TokeniseRequest(string Pan)
    {
        public override string ToString() => nameof(TokeniseRequest);
    }

    private sealed record TokeniseResponse(string? CardToken);
}

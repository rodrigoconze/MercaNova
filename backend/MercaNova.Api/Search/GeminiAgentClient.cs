using System.Net;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;

namespace MercaNova.Api.Search;

// El presupuesto de llamadas y los reintentos se controlan en el loop del agente.
internal sealed class GeminiAgentClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var request = options?.Clone() ?? new ChatOptions();
        request.RawRepresentationFactory = _ => new GenerateContentConfig
        {
            AutomaticContinuation = false,
            HttpOptions = new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } },
        };

        try
        {
            return await base.GetResponseAsync(messages, request, cancellationToken);
        }
        catch (ApiException exception)
        {
            throw new HttpRequestException("Gemini request failed.", statusCode: (HttpStatusCode)exception.StatusCode, inner: null);
        }
    }
}

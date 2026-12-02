using System.Net;

namespace OrderIntake.Tests.TestDoubles;

/// <summary>Programmable <see cref="HttpMessageHandler"/>: each request is answered by the next queued responder.</summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responders = new();

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttpMessageHandler Respond(HttpStatusCode statusCode, string? json = null, Action<HttpResponseMessage>? configure = null)
    {
        _responders.Enqueue((_, _) =>
        {
            var response = new HttpResponseMessage(statusCode);
            if (json is not null)
            {
                response.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            }

            configure?.Invoke(response);
            return Task.FromResult(response);
        });
        return this;
    }

    public FakeHttpMessageHandler Respond(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responders.Enqueue(responder);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (!_responders.TryDequeue(out var responder))
        {
            throw new InvalidOperationException($"Unexpected request {request.Method} {request.RequestUri}.");
        }

        return responder(request, cancellationToken);
    }
}

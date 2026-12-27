using TacitContext.Core.Models;

namespace TacitContext.Core.Tests;

public sealed class ModelClientTests : IDisposable
{
    private readonly ModelDouble _models = new();
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CapturingLoggerFactory _log = new();

    public void Dispose()
    {
        _http.Dispose();
        _models.Dispose();
    }

    private EmbeddingModel Embedding() =>
        new(new ModelClient(_http, TimeProvider.System, _log.CreateLogger("test")),
            new ModelConfig(_models.EmbeddingUrl, "embed", null, ModelProvider.Generic));

    [Fact]
    public void A_key_is_sent_as_a_bearer_token_and_no_key_sends_no_authorization()
    {
        using var keyed = ModelRequest.Post(new ModelConfig(_models.EmbeddingUrl, "embed", new SecretValue("k-1", SecretSource.ConfigFile), ModelProvider.Generic), "x");
        using var open = ModelRequest.Post(new ModelConfig(_models.EmbeddingUrl, "embed", null, ModelProvider.Generic), "x");

        Assert.Equal("Bearer k-1", keyed.Headers.Authorization?.ToString());
        Assert.Null(open.Headers.Authorization);
    }

    [Fact]
    public async Task A_busy_answer_is_retried_and_the_retry_answers()
    {
        _models.ScriptEmbedding(ModelReply.Status(503), ModelReply.Status(429, retryAfterSeconds: 0));

        var vectors = await Embedding().EmbedAsync(["hello"], CancellationToken.None);

        Assert.NotNull(vectors);
        Assert.Equal(3, _models.EmbeddingCalls);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task Three_failures_answer_null_and_log_once_and_the_next_call_tries_again()
    {
        _models.ScriptEmbedding(ModelReply.Status(503), ModelReply.Status(503), ModelReply.Status(503));
        var model = Embedding();

        var failed = await model.EmbedAsync(["hello"], CancellationToken.None);
        var next = await model.EmbedAsync(["hello"], CancellationToken.None);

        Assert.Null(failed);
        Assert.NotNull(next);
        Assert.Equal(4, _models.EmbeddingCalls);
        Assert.Equal("The embedding model did not answer; this call goes on without it", Assert.Single(_log.Entries).Message);
    }

    [Fact]
    public async Task A_client_error_or_a_long_retry_after_is_not_retried()
    {
        _models.ScriptEmbedding(ModelReply.Status(400), ModelReply.Status(429, retryAfterSeconds: 60));
        var model = Embedding();

        Assert.Null(await model.EmbedAsync(["hello"], CancellationToken.None));
        Assert.Null(await model.EmbedAsync(["hello"], CancellationToken.None));

        Assert.Equal(2, _models.EmbeddingCalls);
    }

    [Fact]
    public async Task An_attempt_that_times_out_is_not_retried()
    {
        _models.ScriptEmbedding(ModelReply.Hang());
        var client = new ModelClient(_http, TimeProvider.System, _log.CreateLogger("test"));

        var answer = await client.SendAsync<string>(
            ModelRole.Embedding,
            // Generous enough for a cold loopback connection on busy CI runners while keeping the test fast.
            TimeSpan.FromSeconds(1),
            () => new HttpRequestMessage(HttpMethod.Post, _models.EmbeddingUrl) { Content = new StringContent("{}") },
            (_, _) => Task.FromResult<string?>("answered"),
            CancellationToken.None);

        Assert.Null(answer);
        Assert.Equal(1, _models.EmbeddingCalls);
        Assert.Equal("The embedding model did not answer; this call goes on without it", Assert.Single(_log.Entries).Message);
    }

    [Fact]
    public async Task Vectors_of_different_lengths_are_refused_and_logged()
    {
        _models.Embed = text => text == "short" ? [1f] : [1f, 0f];

        var vectors = await Embedding().EmbedAsync([.. Enumerable.Repeat("long", EmbeddingModel.BatchSize), "short"], CancellationToken.None);

        Assert.Null(vectors);
        Assert.Equal("The embedding model answered vectors of different lengths; this call goes on without it", Assert.Single(_log.Entries).Message);
    }
}

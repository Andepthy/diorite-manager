using System.Net;
using System.Text;
using DioriteManager.Infrastructure.Llm;

namespace DioriteManager.Infrastructure.Tests;

public sealed class OpenAiCompatibleLlmConnectionCheckerTests
{
    [Theory]
    [InlineData("https://api.example.test", "https://api.example.test/v1/models")]
    [InlineData("https://api.example.test/v1", "https://api.example.test/v1/models")]
    [InlineData("https://api.example.test/v1/", "https://api.example.test/v1/models")]
    [InlineData("https://api.example.test/custom/v1/", "https://api.example.test/custom/v1/models")]
    public void BuildModelsUri_NormalizesVersionedBase(string apiBase, string expected)
    {
        Assert.Equal(expected, OpenAiCompatibleLlmConnectionChecker.BuildModelsUri(apiBase).ToString());
    }

    [Fact]
    public async Task CheckAsync_ReturnsDistinctSortedModelsAndSendsBearerKey()
    {
        const string body = """
            {"data":[{"id":"z-model"},{"id":"a-model"},{"id":"A-MODEL"},{"id":""}]}
            """;
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, body));
        var checker = new OpenAiCompatibleLlmConnectionChecker(new HttpClient(handler));

        var result = await checker.CheckAsync("https://api.example.test/v1", "test-key");

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(["a-model", "z-model"], result.Models);
        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.example.test/v1/models", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("test-key", request.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task CheckAsync_ReportsHttpErrorWithSanitizedProviderMessage()
    {
        var handler = new StubHandler(_ => JsonResponse(
            HttpStatusCode.Unauthorized,
            "{\"error\":{\"message\":\"invalid key test-key\"}}"));
        var checker = new OpenAiCompatibleLlmConnectionChecker(new HttpClient(handler));

        var result = await checker.CheckAsync("https://api.example.test/v1", "test-key");

        Assert.False(result.IsSuccess);
        Assert.Contains("401", result.ErrorMessage);
        Assert.Contains("invalid key", result.ErrorMessage);
        Assert.DoesNotContain("test-key", result.ErrorMessage);
        Assert.Contains("***", result.ErrorMessage);
    }

    [Fact]
    public async Task CheckAsync_RejectsUnrecognizedResponse()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, "{}"));
        var checker = new OpenAiCompatibleLlmConnectionChecker(new HttpClient(handler));

        var result = await checker.CheckAsync("https://api.example.test/v1", "test-key");

        Assert.False(result.IsSuccess);
        Assert.Contains("模型列表", result.ErrorMessage);
    }

    [Fact]
    public async Task CheckAsync_ReportsTimeoutWithoutLeakingKey()
    {
        var handler = new StubHandler(_ => throw new TaskCanceledException("simulated timeout"));
        var checker = new OpenAiCompatibleLlmConnectionChecker(new HttpClient(handler));

        var result = await checker.CheckAsync("https://api.example.test/v1", "test-key");

        Assert.False(result.IsSuccess);
        Assert.Contains("超时", result.ErrorMessage);
        Assert.DoesNotContain("test-key", result.ErrorMessage);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string body) => new(statusCode)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(handler(request));
        }
    }
}

using System.Net;
using System.Net.Http.Headers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class PublishHttpErrorMappingTests
{
    [Theory]
    [InlineData(200, false, PublishErrorKind.None)]
    [InlineData(201, false, PublishErrorKind.None)]
    [InlineData(301, false, PublishErrorKind.UnexpectedResponse)]
    [InlineData(400, false, PublishErrorKind.InvalidConfig)]
    [InlineData(401, false, PublishErrorKind.Unauthorized)]
    [InlineData(403, false, PublishErrorKind.Forbidden)]
    [InlineData(403, true, PublishErrorKind.RateLimited)]
    [InlineData(404, false, PublishErrorKind.NotFound)]
    [InlineData(408, false, PublishErrorKind.Timeout)]
    [InlineData(409, false, PublishErrorKind.Conflict)]
    [InlineData(413, false, PublishErrorKind.PayloadTooLarge)]
    [InlineData(422, false, PublishErrorKind.UnexpectedResponse)]
    [InlineData(429, false, PublishErrorKind.RateLimited)]
    [InlineData(500, false, PublishErrorKind.ServerError)]
    [InlineData(503, false, PublishErrorKind.ServerError)]
    [InlineData(504, false, PublishErrorKind.ServerError)]
    public void MapStatus(int status, bool rateLimitExhausted, PublishErrorKind expected) =>
        Assert.Equal(expected, PublishHttpClientBase.MapStatus(status, rateLimitExhausted));

    [Fact]
    public void RetryAfter_Seconds()
    {
        var value = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.FromSeconds(12), PublishHttpClientBase.ParseRetryAfter(value, Now));
    }

    [Fact]
    public void RetryAfter_Date_IsRelativeToNow()
    {
        var value = new RetryConditionHeaderValue(Now.AddSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), PublishHttpClientBase.ParseRetryAfter(value, Now));
    }

    [Fact]
    public void RetryAfter_PastDate_IsZero_AndNullIsNull()
    {
        Assert.Equal(TimeSpan.Zero, PublishHttpClientBase.ParseRetryAfter(new RetryConditionHeaderValue(Now.AddSeconds(-30)), Now));
        Assert.Null(PublishHttpClientBase.ParseRetryAfter(null, Now));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("-5")]
    public void RateLimitReset_Invalid_IsNull(string? value) =>
        Assert.Null(PublishHttpClientBase.ParseRateLimitReset(value, Now));

    [Fact]
    public void RateLimitReset_Epoch()
    {
        var epoch = Now.AddSeconds(90).ToUnixTimeSeconds().ToString();
        Assert.Equal(TimeSpan.FromSeconds(90), PublishHttpClientBase.ParseRateLimitReset(epoch, Now));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(0.0, 30)]
    [InlineData(-3.0, 30)]
    [InlineData(1.0, 5)]
    [InlineData(45.0, 45)]
    [InlineData(999.0, 120)]
    public void ClampTimeout(double? seconds, double expected)
    {
        TimeSpan? input = seconds.HasValue ? TimeSpan.FromSeconds(seconds.Value) : null;
        Assert.Equal(TimeSpan.FromSeconds(expected), PublishHttpClientBase.ClampTimeout(input));
    }

    [Fact]
    public void Factory_PassesClampedTimeout()
    {
        var client = (PublishHttpClientBase)PublishProviderClientFactory.Create(PublishProviderKind.GitHubPullRequest, new FakeHttpMessageHandler(), TimeSpan.FromSeconds(500));
        Assert.Equal(TimeSpan.FromSeconds(120), client.EffectiveTimeout);
    }

    [Fact]
    public async Task ProviderMessage_IsCutTo300Chars()
    {
        var longMessage = new string('m', 2000);
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"" + longMessage + "\"}", HttpStatusCode.InternalServerError);
        var result = await new GitHubPrPublishClient(handler).PublishAsync(Request(GitHub()), null, GitHubToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.ServerError, result.ErrorKind);
        Assert.True(result.Message.Length < 500, result.Message.Length.ToString());
        Assert.DoesNotContain(new string('m', 301), result.Message);
    }

    [Fact]
    public async Task HtmlErrorPage_IsNotEchoed()
    {
        var handler = new FakeHttpMessageHandler().RespondText("<html><body>Proxy error secret-internal-host</body></html>", HttpStatusCode.BadGateway, "text/html");
        var result = await new GitHubPrPublishClient(handler).PublishAsync(Request(GitHub()), null, GitHubToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.ServerError, result.ErrorKind);
        Assert.DoesNotContain("secret-internal-host", result.Message);
    }

    [Fact]
    public async Task ContentLengthOverCap_IsUnexpected()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var content = new ByteArrayContent(new byte[16]);
            content.Headers.ContentLength = PublishHttpClientBase.MaxResponseBytes + 1L;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        var result = await new NotionPublishClient(handler).PublishAsync(Request(Notion()), null, NotionToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
    }

    [Fact]
    public async Task ResponseJustUnderCap_IsRead()
    {
        var page = "{\"object\":\"page\",\"properties\":{},\"pad\":\"" + new string('p', 3 * 1024 * 1024) + "\"}";
        var handler = new FakeHttpMessageHandler().RespondJson(page);
        var result = await new NotionPublishClient(handler).TestConnectionAsync(Notion(), NotionToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task IOException_IsNetwork()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new IOException("connection reset") };
        var result = await new NotionPublishClient(handler).PublishAsync(Request(Notion()), null, NotionToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.Network, result.ErrorKind);
    }

    [Fact]
    public async Task AlreadyCancelledToken_SendsNothing()
    {
        var handler = new FakeHttpMessageHandler();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await new NotionPublishClient(handler).PublishAsync(Request(Notion()), null, NotionToken, cts.Token);
        Assert.Equal(PublishErrorKind.Cancelled, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Client_NeverDisposesHandler()
    {
        var handler = new FakeHttpMessageHandler();
        _ = PublishProviderClientFactory.Create(PublishProviderKind.Notion, handler);
        Assert.False(handler.Disposed);
    }

    [Fact]
    public void DefaultHandler_DisablesRedirects()
    {
        using var handler = PublishProviderClientFactory.CreateDefaultHandler();
        Assert.False(Assert.IsType<HttpClientHandler>(handler).AllowAutoRedirect);
    }
}

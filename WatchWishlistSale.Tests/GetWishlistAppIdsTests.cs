using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WatchWishlistSale.Activities;

namespace WatchWishlistSale.Tests;

public class GetWishlistAppIdsTests
{
    private const string ProfileId = "76561190000000000";

    private static GetWishlistAppIds CreateActivity(HttpMessageHandler handler) =>
        new(new StubHttpClientFactory(handler), NullLogger<GetWishlistAppIds>.Instance);

    private static GetWishlistAppIds CreateActivity(HttpStatusCode statusCode, string body) =>
        CreateActivity(new StubHttpMessageHandler(statusCode, body));

    [Fact]
    public async Task ReturnsAppIdsInResponseOrder()
    {
        GetWishlistAppIds activity = CreateActivity(
            HttpStatusCode.OK,
            """{"response":{"items":[{"appid":10,"priority":1,"date_added":1},{"appid":20,"priority":2,"date_added":2}]}}""");

        List<long> appIds = await activity.GetWishlistAppIdsActivity(ProfileId);

        Assert.Equal([10L, 20L], appIds);
    }

    [Fact]
    public async Task HttpErrorThrowsWithStatusCode()
    {
        GetWishlistAppIds activity = CreateActivity(HttpStatusCode.InternalServerError, string.Empty);

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => activity.GetWishlistAppIdsActivity(ProfileId));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    public async Task UnparsableBodyThrowsJsonException(string body)
    {
        GetWishlistAppIds activity = CreateActivity(HttpStatusCode.OK, body);

        await Assert.ThrowsAsync<JsonException>(() => activity.GetWishlistAppIdsActivity(ProfileId));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"response":{}}""")]
    [InlineData("""{"response":{"items":[]}}""")]
    public async Task ResponseWithoutItemsThrows(string body)
    {
        GetWishlistAppIds activity = CreateActivity(HttpStatusCode.OK, body);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => activity.GetWishlistAppIdsActivity(ProfileId));

        Assert.Equal("Failed to get wishlist items.", exception.Message);
    }

    [Fact]
    public async Task TimeoutPropagates()
    {
        GetWishlistAppIds activity = CreateActivity(new ThrowingHandler(new TaskCanceledException("timeout")));

        await Assert.ThrowsAsync<TaskCanceledException>(() => activity.GetWishlistAppIdsActivity(ProfileId));
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }
}

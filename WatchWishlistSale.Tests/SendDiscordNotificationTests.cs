using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WatchWishlistSale.Activities;
using WatchWishlistSale.Models.Notification;
using WatchWishlistSale.Models.Pricing;
using WatchWishlistSale.Models.Wishlist;

namespace WatchWishlistSale.Tests;

public class SendDiscordNotificationTests
{
    private static SendDiscordNotification CreateActivity(string? webhookUrl)
    {
        Dictionary<string, string?> settings = [];
        if (webhookUrl is not null)
        {
            settings["DISCORD_WEBHOOK_URL"] = webhookUrl;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        StubHttpMessageHandler handler = new(HttpStatusCode.NoContent);
        return new SendDiscordNotification(new StubHttpClientFactory(handler), configuration, NullLogger<SendDiscordNotification>.Instance);
    }

    private static List<SaleNotification> OneNotification() =>
    [
        new(
            new AppDetails
            {
                SteamAppId = 1,
                Name = "x",
                PriceOverview = new PriceOverview { Initial = 100000, Final = 50000, DiscountPercent = 50 },
            },
            null),
    ];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingWebhookThrows(string? webhookSetting)
    {
        SendDiscordNotification activity = CreateActivity(webhookSetting);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => activity.SendDiscordNotificationActivity(OneNotification()));

        Assert.Equal("DISCORD_WEBHOOK_URL is not configured", exception.Message);
    }

    private static SendDiscordNotification CreateActivityWith(RecordingHttpMessageHandler handler)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DISCORD_WEBHOOK_URL"] = "https://discord.example/webhook/test" })
            .Build();
        return new SendDiscordNotification(new StubHttpClientFactory(handler), configuration, NullLogger<SendDiscordNotification>.Instance);
    }

    private static SaleNotification Notification(long id, LowestPriceResult? lowestPrice = null) =>
        new(
            new AppDetails
            {
                SteamAppId = id,
                Name = $"game{id}",
                PriceOverview = new PriceOverview { Currency = "JPY", Initial = 198000, Final = 99000, DiscountPercent = 50 },
            },
            lowestPrice);

    private static List<JsonElement> Fields(RecordedRequest request) =>
        [.. JsonDocument.Parse(request.Body).RootElement.GetProperty("embeds")[0].GetProperty("fields").EnumerateArray()];

    [Fact]
    public async Task PostsOneEmbedFieldPerAppToTheWebhook()
    {
        RecordingHttpMessageHandler handler = new(_ => RecordingHttpMessageHandler.Json(HttpStatusCode.NoContent, string.Empty));
        SendDiscordNotification activity = CreateActivityWith(handler);

        await activity.SendDiscordNotificationActivity([Notification(5, new LowestPriceResult(5, 480m, "JPY", "ITAD"))]);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri("https://discord.example/webhook/test"), request.Uri);
        JsonElement embed = JsonDocument.Parse(request.Body).RootElement.GetProperty("embeds")[0];
        Assert.Equal("Steam Sale Alert", embed.GetProperty("title").GetString());
        JsonElement field = Assert.Single(Fields(request));
        Assert.Equal("game5 -50%", field.GetProperty("name").GetString());
        Assert.Equal(
            "1980円 -> 990円[JPY] (最安値: 480JPY)\nhttps://steamdb.info/app/5/\nhttps://store.steampowered.com/app/5/",
            field.GetProperty("value").GetString());
    }

    [Fact]
    public async Task ShowsUnknownWhenLowestPriceIsMissing()
    {
        RecordingHttpMessageHandler handler = new(_ => RecordingHttpMessageHandler.Json(HttpStatusCode.NoContent, string.Empty));
        SendDiscordNotification activity = CreateActivityWith(handler);

        await activity.SendDiscordNotificationActivity([Notification(6)]);

        Assert.Contains("(最安値: 不明)", Fields(Assert.Single(handler.Requests))[0].GetProperty("value").GetString());
    }

    [Fact]
    public async Task SplitsMoreThan25AppsIntoSeparateRequests()
    {
        RecordingHttpMessageHandler handler = new(_ => RecordingHttpMessageHandler.Json(HttpStatusCode.NoContent, string.Empty));
        SendDiscordNotification activity = CreateActivityWith(handler);

        await activity.SendDiscordNotificationActivity([.. Enumerable.Range(1, 26).Select(id => Notification(id))]);

        Assert.Equal([25, 1], handler.Requests.Select(request => Fields(request).Count));
    }

    [Fact]
    public async Task RejectedWebhookThrowsWithStatusCode()
    {
        RecordingHttpMessageHandler handler = new(_ => RecordingHttpMessageHandler.Json(HttpStatusCode.BadRequest, "bad"));
        SendDiscordNotification activity = CreateActivityWith(handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => activity.SendDiscordNotificationActivity([Notification(1)]));

        Assert.StartsWith("Failed to send Discord notification: 400 ", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith("(bad)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyNotificationsWithoutWebhookDoNotThrow()
    {
        SendDiscordNotification activity = CreateActivity(null);

        await activity.SendDiscordNotificationActivity([]);
    }
}

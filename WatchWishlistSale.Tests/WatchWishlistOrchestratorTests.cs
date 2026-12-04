using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WatchWishlistSale.Activities;
using WatchWishlistSale.Common;
using WatchWishlistSale.Entities;
using WatchWishlistSale.Models.Notification;
using WatchWishlistSale.Models.Pricing;
using WatchWishlistSale.Models.Wishlist;
using WatchWishlistSale.Orchestrations;

namespace WatchWishlistSale.Tests;

public class WatchWishlistOrchestratorTests
{
    private const string ProfileId = "76561190000000000";

    public enum FetchFailure
    {
        WishlistHttpError,
        WishlistTimeout,
        WishlistMalformedBody,
        WishlistEmptyResponse,
        AppDetailsHttpError,
    }

    /// <summary>What the stubbed Steam endpoints return for one orchestration run.</summary>
    private sealed class Scenario
    {
        public Dictionary<long, (int Final, int DiscountPercent)> Apps { get; } = [];

        public HttpStatusCode WishlistStatus { get; set; } = HttpStatusCode.OK;

        public string? WishlistBody { get; set; }

        public bool WishlistTimesOut { get; set; }

        public HttpStatusCode AppDetailsStatus { get; set; } = HttpStatusCode.OK;
    }

    private sealed class RunResult(FakeOrchestrationContext context, RecordingHttpMessageHandler http)
    {
        public FakeOrchestrationContext Context { get; } = context;

        public IReadOnlyList<RecordedRequest> DiscordRequests { get; } =
            [.. http.Requests.Where(request => request.Uri.Host == "discord.example")];
    }

    private static string WishlistJson(Scenario scenario) =>
        scenario.WishlistBody
        ?? JsonSerializer.Serialize(new
        {
            response = new { items = scenario.Apps.Keys.Select(id => new { appid = id, priority = 1, date_added = 1 }) },
        });

    private static string AppDetailsJson(long id, (int Final, int DiscountPercent) price) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new
            {
                success = true,
                data = new
                {
                    type = "game",
                    name = $"game{id}",
                    steam_appid = id,
                    price_overview = new { currency = "JPY", initial = 198000, final = price.Final, discount_percent = price.DiscountPercent },
                },
            },
        });

    private static HttpResponseMessage Respond(Scenario scenario, RecordedRequest request)
    {
        switch (request.Uri.Host)
        {
            case "api.steampowered.com":
                if (scenario.WishlistTimesOut)
                {
                    throw new TaskCanceledException("wishlist request timed out");
                }

                return RecordingHttpMessageHandler.Json(scenario.WishlistStatus, WishlistJson(scenario));
            case "store.steampowered.com":
                var id = long.Parse(System.Web.HttpUtility.ParseQueryString(request.Uri.Query)["appids"]!, System.Globalization.CultureInfo.InvariantCulture);
                return RecordingHttpMessageHandler.Json(scenario.AppDetailsStatus, AppDetailsJson(id, scenario.Apps[id]));
            case "discord.example":
                return RecordingHttpMessageHandler.Json(HttpStatusCode.NoContent, string.Empty);
            default:
                // ITAD and CheapShark: no data, so the lowest price is reported as unknown.
                return RecordingHttpMessageHandler.Json(HttpStatusCode.NotFound, string.Empty);
        }
    }

    private static async Task<RunResult> RunAsync(Scenario scenario, FakeEntityStore store, RecordingHttpMessageHandler? sharedHandler = null)
    {
        RecordingHttpMessageHandler http = sharedHandler ?? new(request => Respond(scenario, request));
        StubHttpClientFactory factory = new(http);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DISCORD_WEBHOOK_URL"] = "https://discord.example/webhook/test",
                ["ITAD_API_KEY"] = "test-key",
            })
            .Build();

        GetWishlistAppIds wishlist = new(factory, NullLogger<GetWishlistAppIds>.Instance);
        GetAppDetails appDetails = new(factory, NullLogger<GetAppDetails>.Instance);
        FilterSaleApps filter = new(NullLogger<FilterSaleApps>.Instance);
        GetLowestPrice lowestPrice = new(factory, configuration, NullLogger<GetLowestPrice>.Instance);
        SendDiscordNotification discord = new(factory, configuration, NullLogger<SendDiscordNotification>.Instance);

        FakeOrchestrationContext context = new(ProfileId, store);
        context.Register<string, List<long>>(FunctionNames.GetWishlistAppIdsActivity, wishlist.GetWishlistAppIdsActivity);
        context.Register<long, AppDetails?>(FunctionNames.GetAppDetailsActivity, appDetails.GetAppDetailsActivity);
        context.Register<List<AppDetails>, List<AppDetails>>(FunctionNames.FilterSaleAppsActivity, apps => Task.FromResult(filter.FilterSaleAppsActivity(apps)));
        context.Register<long, LowestPriceResult?>(FunctionNames.GetLowestPriceActivity, lowestPrice.GetLowestPriceActivity);
        context.Register<List<SaleNotification>>(FunctionNames.SendDiscordNotificationActivity, discord.SendDiscordNotificationActivity);

        await WatchWishlistOrchestrator.RunOrchestrator(context);
        return new RunResult(context, http);
    }

    private static async Task<FakeEntityStore> InitializedStoreAsync(params (long AppId, decimal Price)[] notified)
    {
        FakeEntityStore store = new();
        await store.RunAsync(NotificationStateEntity.OperationGetSnapshot, null);
        foreach ((var appId, var price) in notified)
        {
            await store.RunAsync(NotificationStateEntity.OperationSetNotified, new NotifiedEntry(appId, price));
        }

        return store;
    }

    private static Dictionary<long, decimal> NotifiedPrices(FakeEntityStore store) =>
        JsonSerializer.Deserialize<NotificationState>(store.SerializedState!)!.NotifiedPrices;

    private static string[] NotifiedFieldNames(IEnumerable<RecordedRequest> discordRequests) =>
        [.. discordRequests.SelectMany(request => JsonDocument.Parse(request.Body).RootElement
            .GetProperty("embeds")[0].GetProperty("fields").EnumerateArray()
            .Select(field => field.GetProperty("name").GetString()!))];

    [Fact]
    public async Task NotifiesAnAppWhosePriceChangedAndRecordsTheNewPrice()
    {
        FakeEntityStore store = await InitializedStoreAsync((1, 1500m));
        Scenario scenario = new();
        scenario.Apps[1] = (99000, 50);

        RunResult result = await RunAsync(scenario, store);

        Assert.Equal(1, result.Context.CallCount(FunctionNames.SendDiscordNotificationActivity));
        Assert.Equal(["game1 -50%"], NotifiedFieldNames(result.DiscordRequests));
        Assert.Equal(new Dictionary<long, decimal> { [1] = 990m }, NotifiedPrices(store));
    }

    [Fact]
    public async Task RepeatedRunWithSameFixturesDoesNotNotifyAgain()
    {
        FakeEntityStore store = await InitializedStoreAsync((1, 1500m));
        Scenario scenario = new();
        scenario.Apps[1] = (99000, 50);
        RecordingHttpMessageHandler http = new(request => Respond(scenario, request));

        await RunAsync(scenario, store, http);
        var stateAfterFirstRun = store.SerializedState;
        await RunAsync(scenario, store, http);

        Assert.Single(http.Requests, request => request.Uri.Host == "discord.example");
        Assert.Equal(stateAfterFirstRun, store.SerializedState);

        scenario.Apps[1] = (79000, 60);
        await RunAsync(scenario, store, http);

        Assert.Equal(["game1 -50%", "game1 -60%"], NotifiedFieldNames(http.Requests.Where(request => request.Uri.Host == "discord.example")));
        Assert.Equal(new Dictionary<long, decimal> { [1] = 790m }, NotifiedPrices(store));
    }

    [Fact]
    public async Task FirstRunRecordsStateWithoutNotifying()
    {
        FakeEntityStore store = new();
        Scenario scenario = new();
        scenario.Apps[1] = (99000, 50);

        RunResult result = await RunAsync(scenario, store);

        Assert.Equal(0, result.Context.CallCount(FunctionNames.SendDiscordNotificationActivity));
        Assert.Empty(result.DiscordRequests);
        Assert.Equal(new Dictionary<long, decimal> { [1] = 990m }, NotifiedPrices(store));
    }

    [Fact]
    public async Task EndedSaleIsRemovedAndUnchangedSaleIsKept()
    {
        FakeEntityStore store = await InitializedStoreAsync((1, 990m), (2, 500m));
        Scenario scenario = new();
        scenario.Apps[1] = (99000, 50);
        scenario.Apps[2] = (198000, 0);

        RunResult result = await RunAsync(scenario, store);

        Assert.Empty(result.DiscordRequests);
        Assert.Equal(new Dictionary<long, decimal> { [1] = 990m }, NotifiedPrices(store));
    }

    [Theory]
    [InlineData(FetchFailure.WishlistHttpError, typeof(HttpRequestException), true)]
    [InlineData(FetchFailure.WishlistHttpError, typeof(HttpRequestException), false)]
    [InlineData(FetchFailure.WishlistTimeout, typeof(TaskCanceledException), true)]
    [InlineData(FetchFailure.WishlistTimeout, typeof(TaskCanceledException), false)]
    [InlineData(FetchFailure.WishlistMalformedBody, typeof(JsonException), true)]
    [InlineData(FetchFailure.WishlistMalformedBody, typeof(JsonException), false)]
    [InlineData(FetchFailure.WishlistEmptyResponse, typeof(InvalidOperationException), true)]
    [InlineData(FetchFailure.WishlistEmptyResponse, typeof(InvalidOperationException), false)]
    [InlineData(FetchFailure.AppDetailsHttpError, typeof(HttpRequestException), true)]
    [InlineData(FetchFailure.AppDetailsHttpError, typeof(HttpRequestException), false)]
    public async Task FetchFailureFailsTheRunAndLeavesStateUntouched(FetchFailure failure, Type expectedException, bool previouslyNotified)
    {
        FakeEntityStore store = previouslyNotified ? await InitializedStoreAsync((1, 1500m)) : new FakeEntityStore();
        var stateBefore = store.SerializedState;
        Scenario scenario = new();
        scenario.Apps[1] = (99000, 50);
        switch (failure)
        {
            case FetchFailure.WishlistHttpError:
                scenario.WishlistStatus = HttpStatusCode.InternalServerError;
                break;
            case FetchFailure.WishlistTimeout:
                scenario.WishlistTimesOut = true;
                break;
            case FetchFailure.WishlistMalformedBody:
                scenario.WishlistBody = "{not json";
                break;
            case FetchFailure.WishlistEmptyResponse:
                scenario.WishlistBody = """{"response":{}}""";
                break;
            case FetchFailure.AppDetailsHttpError:
                scenario.AppDetailsStatus = HttpStatusCode.TooManyRequests;
                break;
        }

        RecordingHttpMessageHandler http = new(request => Respond(scenario, request));

        Exception exception = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(scenario, store, http));

        Assert.IsType(expectedException, exception);
        Assert.DoesNotContain(http.Requests, request => request.Uri.Host == "discord.example");
        Assert.Equal(stateBefore, store.SerializedState);
    }
}

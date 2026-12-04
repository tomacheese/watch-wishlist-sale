using Microsoft.Extensions.Logging.Abstractions;
using WatchWishlistSale.Activities;
using WatchWishlistSale.Models.Wishlist;

namespace WatchWishlistSale.Tests;

public class FilterSaleAppsTests
{
    private static readonly FilterSaleApps Activity = new(NullLogger<FilterSaleApps>.Instance);

    private static AppDetails App(long id, int? discountPercent) => new()
    {
        SteamAppId = id,
        Name = $"app{id}",
        PriceOverview = discountPercent is { } percent
            ? new PriceOverview { Initial = 100000, Final = 100000 - (percent * 1000), DiscountPercent = percent }
            : null,
    };

    [Fact]
    public void KeepsOnlyDiscountedApps()
    {
        List<AppDetails> result = Activity.FilterSaleAppsActivity([App(1, 50), App(2, 0), App(3, null), App(4, 10)]);

        Assert.Equal([1L, 4L], result.Select(app => app.SteamAppId));
    }

    [Fact]
    public void EmptyInputReturnsEmpty()
    {
        Assert.Empty(Activity.FilterSaleAppsActivity([]));
    }

    [Fact]
    public void NullInputThrows()
    {
        Assert.Throws<ArgumentNullException>(() => Activity.FilterSaleAppsActivity(null!));
    }
}

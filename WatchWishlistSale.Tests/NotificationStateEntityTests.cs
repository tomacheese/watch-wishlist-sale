using System.Text.Json;
using WatchWishlistSale.Entities;
using WatchWishlistSale.Models.Notification;

namespace WatchWishlistSale.Tests;

public class NotificationStateEntityTests
{
    private static async Task<NotificationSnapshot> GetSnapshotAsync(FakeEntityStore store)
    {
        var result = await store.RunAsync(NotificationStateEntity.OperationGetSnapshot, null);
        return JsonSerializer.Deserialize<NotificationSnapshot>(JsonSerializer.Serialize(result))!;
    }

    [Fact]
    public async Task EntityHasNoStateUntilFirstOperation()
    {
        FakeEntityStore store = new();

        Assert.Null(store.SerializedState);

        NotificationSnapshot first = await GetSnapshotAsync(store);

        Assert.True(first.IsFirstRun);
        Assert.NotNull(store.SerializedState);
    }

    [Fact]
    public async Task OnlyFirstSnapshotReportsFirstRun()
    {
        FakeEntityStore store = new();

        NotificationSnapshot first = await GetSnapshotAsync(store);
        NotificationSnapshot second = await GetSnapshotAsync(store);

        Assert.True(first.IsFirstRun);
        Assert.False(second.IsFirstRun);
    }

    [Fact]
    public async Task SetNotifiedRecordsPriceAndOverwritesIt()
    {
        FakeEntityStore store = new();

        await store.RunAsync(NotificationStateEntity.OperationSetNotified, new NotifiedEntry(7, 500m));
        await store.RunAsync(NotificationStateEntity.OperationSetNotified, new NotifiedEntry(7, 300m));
        NotificationSnapshot snapshot = await GetSnapshotAsync(store);

        Assert.Equal(new Dictionary<long, decimal> { [7] = 300m }, snapshot.NotifiedPrices);
    }

    [Fact]
    public async Task RemoveNotifiedDeletesOnlyTheGivenApp()
    {
        FakeEntityStore store = new();
        await store.RunAsync(NotificationStateEntity.OperationSetNotified, new NotifiedEntry(1, 100m));
        await store.RunAsync(NotificationStateEntity.OperationSetNotified, new NotifiedEntry(2, 200m));

        await store.RunAsync(NotificationStateEntity.OperationRemoveNotified, 1L);
        await store.RunAsync(NotificationStateEntity.OperationRemoveNotified, 999L);
        NotificationSnapshot snapshot = await GetSnapshotAsync(store);

        Assert.Equal(new Dictionary<long, decimal> { [2] = 200m }, snapshot.NotifiedPrices);
    }
}

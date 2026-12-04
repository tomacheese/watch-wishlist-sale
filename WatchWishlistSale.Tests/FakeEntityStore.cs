using System.Text.Json;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;
using WatchWishlistSale.Entities;

namespace WatchWishlistSale.Tests;

/// <summary>
/// Persists the serialized state of a <see cref="NotificationStateEntity"/> between operations,
/// so several orchestration runs can share one entity like the real service does.
/// </summary>
internal sealed class FakeEntityStore
{
    /// <summary>Gets the serialized entity state, or null while the entity has never been operated on.</summary>
    public string? SerializedState { get; set; }

    /// <summary>Runs one operation on the real entity class and returns its result.</summary>
    public async Task<object?> RunAsync(string operationName, object? input)
    {
        FakeEntityOperation operation = new(this, operationName, input);
        return await ((ITaskEntity)new NotificationStateEntity()).RunAsync(operation);
    }

    private sealed class FakeEntityOperation(FakeEntityStore store, string name, object? input) : TaskEntityOperation
    {
        private readonly FakeEntityState state = new(store);

        public override string Name => name;

        public override TaskEntityContext Context { get; } = new FakeEntityContext();

        public override TaskEntityState State => state;

        public override bool HasInput => input is not null;

        public override object? GetInput(Type inputType) =>
            JsonSerializer.Deserialize(JsonSerializer.Serialize(input), inputType);
    }

    private sealed class FakeEntityContext : TaskEntityContext
    {
        public override EntityInstanceId Id { get; } = new("NotificationStateEntity", "fake-profile");

        public override void SignalEntity(EntityInstanceId id, string operationName, object? input = null, SignalEntityOptions? options = null) =>
            throw new NotSupportedException();

        public override string ScheduleNewOrchestration(TaskName name, object? input = null, StartOrchestrationOptions? options = null) =>
            throw new NotSupportedException();
    }

    private sealed class FakeEntityState(FakeEntityStore store) : TaskEntityState
    {
        public override bool HasState => store.SerializedState is not null;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2263", Justification = "The state type is only known at runtime.")]
        public override object? GetState(Type type) =>
            store.SerializedState is null ? null : JsonSerializer.Deserialize(store.SerializedState, type);

        public override void SetState(object? state) =>
            store.SerializedState = state is null ? null : JsonSerializer.Serialize(state);
    }
}

/// <summary>Routes the orchestrator's entity calls to a <see cref="FakeEntityStore"/>.</summary>
internal sealed class FakeEntityFeature(FakeEntityStore store) : TaskOrchestrationEntityFeature
{
    public override async Task<TResult> CallEntityAsync<TResult>(
        EntityInstanceId id, string operationName, object? input = null, CallEntityOptions? options = null)
    {
        var result = await store.RunAsync(operationName, input);
        return JsonSerializer.Deserialize<TResult>(JsonSerializer.Serialize(result))!;
    }

    public override async Task CallEntityAsync(
        EntityInstanceId id, string operationName, object? input = null, CallEntityOptions? options = null) =>
        await store.RunAsync(operationName, input);

    public override Task SignalEntityAsync(
        EntityInstanceId id, string operationName, object? input = null, SignalEntityOptions? options = null) =>
        throw new NotSupportedException();

    public override Task<IAsyncDisposable> LockEntitiesAsync(IEnumerable<EntityInstanceId> entityIds) =>
        throw new NotSupportedException();

    public override bool InCriticalSection([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IReadOnlyList<EntityInstanceId>? entityIds) =>
        throw new NotSupportedException();
}

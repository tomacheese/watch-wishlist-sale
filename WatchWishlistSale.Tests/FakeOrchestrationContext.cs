using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WatchWishlistSale.Tests;

/// <summary>
/// Runs an orchestrator function from start to finish in memory.
/// Activities are plain delegates registered by name, timers complete immediately,
/// and retry options are ignored (an activity exception propagates unchanged).
/// </summary>
internal sealed class FakeOrchestrationContext(string profileId, FakeEntityStore entityStore) : TaskOrchestrationContext
{
    private static readonly DateTime FixedNow = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<string, Func<object?, Task<object?>>> activities = [];
    private readonly FakeEntityFeature entities = new(entityStore);

    public override TaskName Name => "FakeOrchestration";

    public override string InstanceId => "fake-instance";

    public override ParentOrchestrationInstance? Parent => null;

    public override DateTime CurrentUtcDateTime => FixedNow;

    public override bool IsReplaying => false;

    public override TaskOrchestrationEntityFeature Entities => entities;

    protected override ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;

    public List<(string Name, object? Input)> Calls { get; } = [];

    public List<DateTime> Timers { get; } = [];

    public void Register<TInput, TOutput>(string name, Func<TInput, Task<TOutput>> handler) =>
        activities[name] = async input => await handler((TInput)input!);

    public void Register<TInput>(string name, Func<TInput, Task> handler) =>
        activities[name] = async input =>
        {
            await handler((TInput)input!);
            return null;
        };

    public int CallCount(string name) => Calls.Count(call => call.Name == name);

    public override async Task<TResult> CallActivityAsync<TResult>(TaskName name, object? input = null, TaskOptions? options = null)
    {
        Calls.Add((name.Name, input));
        if (!activities.TryGetValue(name.Name, out Func<object?, Task<object?>>? handler))
        {
            throw new InvalidOperationException($"No activity registered for '{name.Name}'");
        }

        return (TResult)(await handler(input))!;
    }

    public override Task CreateTimer(DateTime fireAt, CancellationToken cancellationToken)
    {
        Timers.Add(fireAt);
        return Task.CompletedTask;
    }

    public override T? GetInput<T>() where T : default => (T?)(object?)profileId;

    public override Task<TResult> CallSubOrchestratorAsync<TResult>(TaskName orchestratorName, object? input = null, TaskOptions? options = null) =>
        throw new NotSupportedException();

    public override void ContinueAsNew(object? newInput = null, bool preserveUnprocessedEvents = true) =>
        throw new NotSupportedException();

    public override Guid NewGuid() => throw new NotSupportedException();

    public override void SendEvent(string instanceId, string eventName, object payload) =>
        throw new NotSupportedException();

    public override void SetCustomStatus(object? customStatus) => throw new NotSupportedException();

    public override Task<T> WaitForExternalEvent<T>(string eventName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

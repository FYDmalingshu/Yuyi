using Yuyi.Core.Providers;

namespace Yuyi.Tests;

public sealed class PriorityGateTests
{
    [Fact]
    public async Task HighPriorityWaiter_RunsBeforeQueuedNormalWaiters()
    {
        using var gate = new PriorityGate();
        using var first = await gate.AcquireAsync(highPriority: false);
        var order = new List<string>();
        var low1 = Task.Run(async () =>
        {
            using var lease = await gate.AcquireAsync(highPriority: false);
            order.Add("low1");
        });
        await Task.Delay(80);
        var low2 = Task.Run(async () =>
        {
            using var lease = await gate.AcquireAsync(highPriority: false);
            order.Add("low2");
        });
        await Task.Delay(80);
        var high = Task.Run(async () =>
        {
            using var lease = await gate.AcquireAsync(highPriority: true);
            order.Add("high");
        });
        await Task.Delay(80);
        Assert.False(high.IsCompleted);

        first.Dispose();
        await Task.WhenAll(low1, low2, high).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { "high", "low1", "low2" }, order);
    }

    [Fact]
    public async Task CanceledQueuedWaiter_DoesNotBlockNextWaiter()
    {
        using var gate = new PriorityGate();
        using var first = await gate.AcquireAsync(highPriority: false);
        var canceledSource = new CancellationTokenSource();
        var canceled = gate.AcquireAsync(highPriority: false, canceledSource.Token);
        canceledSource.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

        first.Dispose();
        using var next = await gate.AcquireAsync(highPriority: true).WaitAsync(TimeSpan.FromSeconds(1));
        Assert.NotNull(next);
    }
}

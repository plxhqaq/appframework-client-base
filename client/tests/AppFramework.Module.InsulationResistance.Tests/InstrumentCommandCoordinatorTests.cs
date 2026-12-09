using AppFramework.Hardware.Instrument;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InstrumentCommandCoordinatorTests
{
    [Fact]
    public async Task SameInstrument_WaitsForPreviousLogicalCommand()
    {
        InstrumentCommandCoordinator coordinator = new();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("");
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task first = coordinator.ExecuteAsync(instrument, async _ =>
        {
            entered.SetResult();
            await release.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Task second = coordinator.ExecuteAsync(instrument, _ =>
        {
            secondEntered.SetResult();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<TimeoutException>(() => second.WaitAsync(TimeSpan.FromMilliseconds(100)));
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(secondEntered.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task DifferentInstruments_ExecuteConcurrently()
    {
        InstrumentCommandCoordinator coordinator = new();
        FakeInstrument firstInstrument = InsulationResistanceFakes.CreateInstrument("");
        FakeInstrument secondInstrument = InsulationResistanceFakes.CreateInstrument("");
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task first = coordinator.ExecuteAsync(firstInstrument, async _ =>
        {
            entered.SetResult();
            await release.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(1));

        await coordinator.ExecuteAsync(secondInstrument, _ => Task.CompletedTask)
            .WaitAsync(TimeSpan.FromSeconds(1));

        release.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(1));
    }
}

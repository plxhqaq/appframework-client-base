using System.Text;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Hardware.Instrument.TH2690.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Builder;

namespace AppFramework.Hardware.Instrument.Serial.Tests;

public sealed class Th2690DiagnosticsViewModelTests
{
    static Th2690DiagnosticsViewModelTests() => RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();

    [Fact]
    public async Task SafetyStop_HoldsSharedCoordinatorForEntireSequence()
    {
        TaskCompletionSource firstStopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirstStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool blockSafetyStop = false;
        FakeDuplexStream stream = null!;
        stream = new(async (bytes, token) =>
        {
            string command = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
            if (command == Th2690Commands.IdentityQuery)
            {
                stream.Enqueue("ACME,TH2690,SN123,FW1.0\n");
            }
            else if (command == Th2690Commands.Stop && blockSafetyStop)
            {
                firstStopEntered.TrySetResult();
                await releaseFirstStop.Task.WaitAsync(token);
            }
        });
        using Th2690Transport transport = new(stream);
        using Th2690Device device = new("th2690", new Th2690ConnectionOptions(), transport);
        InstrumentCommandCoordinator coordinator = new();
        using Th2690DiagnosticsViewModel viewModel = new(device, device, coordinator);
        Assert.True(await device.ConnectAsync());
        blockSafetyStop = true;

        Task safetyStop = ExecuteToTask(viewModel.SafetyStopCommand.Execute());
        await firstStopEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task competingStop = coordinator.ExecuteAsync(
            device, _ => Task.CompletedTask);
        bool competitorCompletedWhileBlocked = competingStop.IsCompleted;
        string[] commandsWhileBlocked = [.. stream.Commands];
        releaseFirstStop.TrySetResult();

        await Task.WhenAll(safetyStop, competingStop).WaitAsync(TimeSpan.FromSeconds(5));
        blockSafetyStop = false;

        Assert.False(competitorCompletedWhileBlocked);
        Assert.Equal([Th2690Commands.Stop], commandsWhileBlocked.Skip(4));
        Assert.Equal(
            [Th2690Commands.Stop, Th2690Commands.SourceOff, Th2690Commands.AmmeterOff],
            stream.Commands.Skip(4));
    }

    private static Task ExecuteToTask<T>(IObservable<T> observable)
    {
        TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CompletionObserver<T> observer = new(completion);
        IDisposable subscription = observable.Subscribe(observer);
        observer.Attach(subscription);
        return completion.Task;
    }

    private sealed class CompletionObserver<T>(TaskCompletionSource<T> completion) : IObserver<T>
    {
        private int _completed;
        private IDisposable? _subscription;

        public void Attach(IDisposable subscription)
        {
            _subscription = subscription;
            if (Volatile.Read(ref _completed) != 0)
            {
                subscription.Dispose();
            }
        }

        public void OnNext(T value)
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
            {
                _subscription?.Dispose();
                completion.TrySetResult(value);
            }
        }

        public void OnError(Exception error)
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
            {
                _subscription?.Dispose();
                completion.TrySetException(error);
            }
        }

        public void OnCompleted()
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
            {
                _subscription?.Dispose();
                completion.TrySetResult(default!);
            }
        }
    }
}

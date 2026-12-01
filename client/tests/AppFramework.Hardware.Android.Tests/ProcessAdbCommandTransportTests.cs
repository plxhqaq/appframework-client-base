namespace AppFramework.Hardware.Android.Tests;

public sealed class ProcessAdbCommandTransportTests
{
    [Fact]
    public async Task ValidationAndDispose_RejectBeforeAnyProcessCanStart()
    {
        using ProcessAdbCommandTransport transport = new("adb-must-not-be-started");

        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.ExecuteAsync(null!, TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.ExecuteAsync([], TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.ExecuteAsync([null!], TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => transport.ExecuteAsync(["devices"], TimeSpan.Zero));

        transport.Dispose();
        transport.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.ExecuteAsync(["devices"], TimeSpan.FromSeconds(1)));
    }
}

namespace AppFramework.Hardware.Android.Tests;

public sealed class AndroidBoardCommandCoordinatorTests
{
    [Fact]
    public void GetGate_SameDevice_ReturnsSharedGate()
    {
        using AdbAndroidDevice device = CreateDevice("device-a");
        AndroidBoardCommandCoordinator coordinator = new();

        AndroidBoardCommandGate first = coordinator.GetGate(device);
        AndroidBoardCommandGate second = coordinator.GetGate(device);

        Assert.Same(first, second);
    }

    [Fact]
    public void GetGate_DifferentDevices_ReturnsIndependentGates()
    {
        using AdbAndroidDevice firstDevice = CreateDevice("device-a");
        using AdbAndroidDevice secondDevice = CreateDevice("device-b");
        AndroidBoardCommandCoordinator coordinator = new();

        AndroidBoardCommandGate first = coordinator.GetGate(firstDevice);
        AndroidBoardCommandGate second = coordinator.GetGate(secondDevice);

        Assert.NotSame(first, second);
        Assert.True(first.TryEnter());
        Assert.True(second.TryEnter());
        first.Release();
        second.Release();
    }

    [Fact]
    public void GetGate_RecreatedDeviceWithSameName_ReturnsSharedGate()
    {
        using AdbAndroidDevice firstDevice = CreateDevice("device-a");
        using AdbAndroidDevice recreatedDevice = CreateDevice("device-a");
        AndroidBoardCommandCoordinator coordinator = new();

        Assert.Same(coordinator.GetGate(firstDevice), coordinator.GetGate(recreatedDevice));
    }

    [Fact]
    public void TryEnter_BusyGate_RejectsWithoutWaitingAndCanBeReleased()
    {
        using AdbAndroidDevice device = CreateDevice("device-a");
        AndroidBoardCommandGate gate = new AndroidBoardCommandCoordinator().GetGate(device);

        Assert.False(gate.IsBusy);
        Assert.True(gate.TryEnter());
        Assert.True(gate.IsBusy);
        Assert.False(gate.TryEnter());
        gate.Release();
        Assert.False(gate.IsBusy);
        Assert.True(gate.TryEnter());
        gate.Release();
    }

    private static AdbAndroidDevice CreateDevice(string name)
        => new(name, new AdbConnectionOptions { SerialNumber = name });
}

namespace AppFramework.Hardware.Android.Tests;

public sealed class AdbConnectionOptionsTests
{
    [Fact]
    public void Defaults_UseBundledAdbOrPathFallback_AndReviewedIntervals()
    {
        AdbConnectionOptions options = new();
        string bundledPath = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");

        Assert.Equal(string.Empty, options.SerialNumber);
        Assert.Equal(File.Exists(bundledPath) ? bundledPath : "adb", options.AdbPath);
        Assert.Equal(5000, options.CommandTimeoutMs);
        Assert.Equal(800, options.DefaultIntervalMs);
        Assert.Equal(60000, options.CommandWatchdogMs);
        Assert.Equal(TimeSpan.FromSeconds(60), options.CommandWatchdog);
    }

    [Fact]
    public void Validate_AcceptsZeroInterval_WhenSerialNumberIsExplicit()
    {
        AdbConnectionOptions options = new()
        {
            SerialNumber = "SERIAL-1",
            DefaultIntervalMs = 0
        };

        options.Validate();
    }

    [Theory]
    [InlineData(5000)]
    [InlineData(4000)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_RejectsWatchdogNotAboveCommandTimeout(int watchdogMs)
    {
        AdbConnectionOptions options = new()
        {
            SerialNumber = "SERIAL-1",
            CommandTimeoutMs = 5000,
            CommandWatchdogMs = watchdogMs
        };

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal(nameof(AdbConnectionOptions.CommandWatchdogMs), error.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Validate_RejectsEmptySerialNumber(string? serialNumber)
    {
        AdbConnectionOptions options = new() { SerialNumber = serialNumber! };

        Assert.ThrowsAny<ArgumentException>(() => options.Validate());
        Assert.ThrowsAny<ArgumentException>(() => new AdbAndroidDevice("android", options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_RejectsNonPositiveCommandTimeout(int timeout)
    {
        AdbConnectionOptions options = new() { SerialNumber = "SERIAL-1", CommandTimeoutMs = timeout };

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal(nameof(AdbConnectionOptions.CommandTimeoutMs), error.ParamName);
    }

    [Fact]
    public void Validate_RejectsNegativeInterval()
    {
        AdbConnectionOptions options = new() { SerialNumber = "SERIAL-1", DefaultIntervalMs = -1 };

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal(nameof(AdbConnectionOptions.DefaultIntervalMs), error.ParamName);
    }
}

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
        Assert.Equal(500, options.ReadIntervalMs);
        Assert.Equal(800, options.WriteIntervalMs);
        Assert.Equal(1000, options.SpecialIntervalMs);
    }

    [Fact]
    public void Validate_AcceptsZeroIntervals_WhenSerialNumberIsExplicit()
    {
        AdbConnectionOptions options = new()
        {
            SerialNumber = "SERIAL-1",
            DefaultIntervalMs = 0,
            ReadIntervalMs = 0,
            WriteIntervalMs = 0,
            SpecialIntervalMs = 0
        };

        options.Validate();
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

    [Theory]
    [InlineData("DefaultIntervalMs")]
    [InlineData("ReadIntervalMs")]
    [InlineData("WriteIntervalMs")]
    [InlineData("SpecialIntervalMs")]
    public void Validate_RejectsNegativeIntervals(string propertyName)
    {
        AdbConnectionOptions options = new() { SerialNumber = "SERIAL-1" };
        switch (propertyName)
        {
            case "DefaultIntervalMs": options = new() { SerialNumber = "SERIAL-1", DefaultIntervalMs = -1 }; break;
            case "ReadIntervalMs": options = new() { SerialNumber = "SERIAL-1", ReadIntervalMs = -1 }; break;
            case "WriteIntervalMs": options = new() { SerialNumber = "SERIAL-1", WriteIntervalMs = -1 }; break;
            case "SpecialIntervalMs": options = new() { SerialNumber = "SERIAL-1", SpecialIntervalMs = -1 }; break;
        }

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal(propertyName, error.ParamName);
    }
}

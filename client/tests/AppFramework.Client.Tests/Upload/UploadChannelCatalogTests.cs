using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;

namespace AppFramework.Client.Tests.Upload;

/// <summary>
/// <see cref="UploadChannelCatalog"/> 的通道目录：由 DI 通道集合建表、重复标识保留首个、
/// 空白标识忽略。
/// 为什么值得测：装配器用目录判定「通道是否已知」，目录若误判会把新通道（如 MESSendValue）
/// 的通道视图整段丢掉，上传内容静默退化为全量或空集。
/// </summary>
public sealed class UploadChannelCatalogTests
{
    private sealed class StubChannel : IResultUploadChannel
    {
        public StubChannel(string channelId) => ChannelId = channelId;

        public string ChannelId { get; }

        public bool IsEnabled => true;

        public Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    [Fact]
    public void IsKnown_RegisteredChannel_ReturnsTrue()
    {
        UploadChannelCatalog catalog = new([new StubChannel("MES")]);

        Assert.True(catalog.IsKnown("MES"));
    }

    [Fact]
    public void IsKnown_UnknownChannel_ReturnsFalse()
    {
        UploadChannelCatalog catalog = new([new StubChannel("MES")]);

        Assert.False(catalog.IsKnown("IoT"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsKnown_BlankChannelId_ReturnsFalse(string? channelId)
    {
        UploadChannelCatalog catalog = new([new StubChannel("MES")]);

        Assert.False(catalog.IsKnown(channelId));
    }

    [Fact]
    public void Constructor_NullOrBlankChannelIds_AreIgnored()
    {
        UploadChannelCatalog catalog = new([null!, new StubChannel(""), new StubChannel("  "), new StubChannel("MES")]);

        Assert.Single(catalog.All);
        Assert.True(catalog.IsKnown("MES"));
    }

    [Fact]
    public void Constructor_DuplicateChannelId_KeepsFirstRegistration()
    {
        StubChannel first = new("MES");
        StubChannel second = new("MES");

        UploadChannelCatalog catalog = new([first, second]);

        Assert.Single(catalog.All);
        Assert.True(catalog.TryGet("MES", out IResultUploadChannel channel));
        Assert.Same(first, channel);
    }

    [Fact]
    public void TryGet_MissingChannel_ReturnsFalse()
    {
        UploadChannelCatalog catalog = new([new StubChannel("MES")]);

        Assert.False(catalog.TryGet("MQTT", out _));
    }

    [Fact]
    public void All_ContainsEveryDistinctChannel()
    {
        UploadChannelCatalog catalog = new(
        [
            new StubChannel("MES"),
            new StubChannel("MESSendValue"),
            new StubChannel("IoT"),
            new StubChannel("DataSend"),
            new StubChannel("MQTT"),
        ]);

        Assert.Equal(5, catalog.All.Count);
        Assert.All(
            new[] { "MES", "MESSendValue", "IoT", "DataSend", "MQTT" },
            channelId => Assert.True(catalog.IsKnown(channelId)));
    }
}

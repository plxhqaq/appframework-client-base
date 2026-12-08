using System.Text.Json;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.Upload.UploadRetry;

namespace AppFramework.Client.Tests.Upload;

/// <summary>
/// 上传失败缓存重发的存储与载荷序列化护栏。
/// 载荷必须能完整往返，否则重发时会丢字段或直接反序列化失败而进死信。
/// </summary>
public sealed class UploadRetryStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"upload-retry-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 测试收尾清理失败不影响结论
        }
    }

    private static TestResultUploadPayload SamplePayload() => new()
    {
        OverallOk = true,
        OverallLevel = "OK",
        SerialNumber = "SN-001",
        StationNumber = "1#工位",
        StationName = "工位1",
        ArchiveName = "档案A",
        ModuleId = "InternalResistance",
        FinishedAt = DateTimeOffset.Parse("2026-12-07T10:00:00+08:00"),
        RunTimeSeconds = 12.5,
        Operator = "张三",
        Branch = "resistance",
        AppVersion = "1.0.0.99",
        Items =
        [
            new UploadTestItem
            {
                ItemName = "工位1-CH1",
                Value = 1.23e6,
                IsOk = true,
                IsJudged = true,
                Unit = "Ω",
                MinValue = 1e6,
                MaxValue = 1e12
            }
        ],
        AllowedChannelIds = ["MESRelay"]
    };

    [Fact]
    public void Payload_RoundTripsThroughJson()
    {
        TestResultUploadPayload original = SamplePayload();
        string json = JsonSerializer.Serialize(original);
        TestResultUploadPayload? restored = JsonSerializer.Deserialize<TestResultUploadPayload>(json);

        Assert.NotNull(restored);
        Assert.Equal(original.OverallOk, restored!.OverallOk);
        Assert.Equal(original.SerialNumber, restored.SerialNumber);
        Assert.Equal(original.StationNumber, restored.StationNumber);
        Assert.Equal(original.ModuleId, restored.ModuleId);
        Assert.Equal(original.FinishedAt, restored.FinishedAt);
        Assert.Equal(original.Items.Count, restored.Items.Count);
        Assert.Equal(original.Items[0].ItemName, restored.Items[0].ItemName);
        Assert.Equal(original.Items[0].Value, restored.Items[0].Value);
        Assert.Equal(original.Items[0].Unit, restored.Items[0].Unit);
        Assert.Equal(original.AllowedChannelIds, restored.AllowedChannelIds);
    }

    [Fact]
    public async Task Store_SavesLoadsDueDeletesAndMovesToDead()
    {
        FileUploadRetryStore store = new(_root);
        UploadRetryEntry entry = new()
        {
            ChannelId = "MESRelay",
            IdempotencyKey = "MESRelay|InternalResistance|SN-001|2026-12-07T10:00:00.0000000+08:00",
            CacheDirectory = "MesRelayCache",
            CreatedAt = DateTimeOffset.Now,
            NextAttemptAt = DateTimeOffset.Now.AddSeconds(-1),
            Attempt = 0,
            LastError = "网络不通",
            PayloadJson = JsonSerializer.Serialize(SamplePayload())
        };

        await store.SaveAsync(entry);
        Assert.Equal(1, await store.CountAsync());

        IReadOnlyList<UploadRetryEntry> due = await store.LoadDueAsync(DateTimeOffset.Now);
        UploadRetryEntry loaded = Assert.Single(due);
        Assert.Equal("MESRelay", loaded.ChannelId);
        Assert.Equal("MesRelayCache", loaded.CacheDirectory);
        Assert.Equal("网络不通", loaded.LastError);
        Assert.NotNull(loaded.FilePath);
        Assert.StartsWith(store.GetPendingDirectory("MesRelayCache"), loaded.FilePath!);

        // 未到期的记录不应被取出
        loaded.NextAttemptAt = DateTimeOffset.Now.AddMinutes(10);
        await store.SaveAsync(loaded);
        Assert.Empty(await store.LoadDueAsync(DateTimeOffset.Now));

        await store.MoveToDeadAsync(loaded);
        Assert.Equal(0, await store.CountAsync());
        Assert.True(Directory.Exists(store.GetDeadDirectory("MesRelayCache")));
    }

    [Fact]
    public async Task Store_KeepsEntriesOfDifferentCacheDirectoriesApart()
    {
        FileUploadRetryStore store = new(_root);
        await store.SaveAsync(NewEntry("MES", "MesUploadTestCache"));
        await store.SaveAsync(NewEntry("DataSend", "DataSendCache"));

        IReadOnlyList<UploadRetryEntry> due = await store.LoadDueAsync(DateTimeOffset.Now);
        Assert.Equal(2, due.Count);
        Assert.Equal(new[] { "DataSendCache", "MesUploadTestCache" }, due.Select(e => e.CacheDirectory).Order().ToArray());
        Assert.Equal(2, await store.CountAsync());
    }

    private static UploadRetryEntry NewEntry(string channelId, string cacheDirectory) => new()
    {
        ChannelId = channelId,
        IdempotencyKey = $"{channelId}|{cacheDirectory}",
        CacheDirectory = cacheDirectory,
        CreatedAt = DateTimeOffset.Now,
        NextAttemptAt = DateTimeOffset.Now.AddSeconds(-1),
        PayloadJson = JsonSerializer.Serialize(SamplePayload())
    };

    [Fact]
    public async Task Store_SkipsCorruptFilesWithoutThrowing()
    {
        FileUploadRetryStore store = new(_root);
        Directory.CreateDirectory(Path.Combine(store.GetPendingDirectory("MesRelayCache"), "MESRelay"));
        await File.WriteAllTextAsync(Path.Combine(store.GetPendingDirectory("MesRelayCache"), "MESRelay", "20260101000000000_bad.json"), "{ not json");

        Assert.Empty(await store.LoadDueAsync(DateTimeOffset.Now));
    }
}

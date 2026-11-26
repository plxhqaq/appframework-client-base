using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Upload;

/// <summary>
/// <see cref="MesSendValueMapper"/> 的六个报文字段映射：修复「SendValues 死配置」后
/// 该映射器是 MES 过站上报的唯一出口。
/// 为什么值得测：<c>CHECKRESULT</c> 取 "1"/"0"（老程序现场约定，不是 OK/NG）、
/// 时间为毫秒精度，写错会让 MES 侧静默拒收或错判合格。
/// </summary>
public sealed class MesSendValueMapperTests : IDisposable
{
    private readonly string _baseDir;

    public MesSendValueMapperTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "appfw-mes-sendvalue-tests", Guid.NewGuid().ToString("N"));
    }

    private ConfigManager CreateManager() =>
        new(new ConfigOptions
        {
            BaseDirectory = _baseDir,
            EnableFileWatcher = false,
            BackupCorruptedFile = true,
        });

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    private static TestResultUploadPayload NewPayload(bool overallOk) => new()
    {
        OverallOk = overallOk,
        SerialNumber = "SN-20240101-001",
        StationNumber = "1#工位",
        StationName = "扭矩工位一",
        FinishedAt = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(8)),
        Items = [],
    };

    [Fact]
    public void Map_PassResult_WritesSixFieldsWithLegacyConventions()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new MesApiSettings { DeviceName = "MES-01" });
        MesSendValueMapper mapper = new(manager);

        MesSendValue value = mapper.Map(NewPayload(overallOk: true));

        Assert.Equal("MES-01", value.DeviceNo);
        Assert.Equal("SN-20240101-001", value.SnNo);
        Assert.Equal("1#工位", value.CheckStation);
        Assert.Equal("1", value.CheckResult);
        Assert.Equal("2024-01-02 03:04:05.678", value.CreateTime);
    }

    [Fact]
    public void Map_FailResult_CheckResultIsZero()
    {
        using ConfigManager manager = CreateManager();
        MesSendValueMapper mapper = new(manager);

        MesSendValue value = mapper.Map(NewPayload(overallOk: false));

        Assert.Equal("0", value.CheckResult);
    }

    [Fact]
    public void Map_DeviceNameNotConfigured_FallsBackToMachineName()
    {
        using ConfigManager manager = CreateManager();
        MesSendValueMapper mapper = new(manager);

        MesSendValue value = mapper.Map(NewPayload(overallOk: true));

        Assert.Equal(Environment.MachineName, value.DeviceNo);
    }

    [Fact]
    public void Map_DeviceNameSharedWithTestUploadChannel()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new MesApiSettings { DeviceName = "MES-01" });
        MesSendValueMapper mapper = new(manager);

        // 过站上报与测试结果上报共用 MesApiSettings.DeviceName，避免同一台设备两个名字
        Assert.Equal(
            manager.Get<MesApiSettings>().DeviceName,
            mapper.Map(NewPayload(overallOk: true)).DeviceNo);
    }
}

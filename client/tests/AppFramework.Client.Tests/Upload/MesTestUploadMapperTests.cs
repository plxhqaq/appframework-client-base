using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Upload;

/// <summary>
/// <see cref="MesTestUploadMapper"/> 的设备名称落点：老程序
/// （<c>StateCompleted.SendTestUploadValues</c>）把「设备名称」填进 <c>fixtureid</c>（机台编码），
/// <c>computerid</c>（机器编号/电脑名称）固定是机器名。
/// 为什么值得测：两者填反后 MES 会把记录挂到错误的机台上，本地看上传成功、现场查数据却对不上。
/// </summary>
public sealed class MesTestUploadMapperTests : IDisposable
{
    private readonly string _baseDir;

    public MesTestUploadMapperTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "appfw-mes-testupload-tests", Guid.NewGuid().ToString("N"));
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
    public void Map_DeviceNameGoesToFixtureId_ComputerIdStaysMachineName()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new MesApiSettings { DeviceName = "MES-01" });
        MesTestUploadMapper mapper = new(manager);

        MesTestUploadRequest request = mapper.Map(NewPayload(overallOk: true));

        // 机台编码 = 配置的设备名称；机器编号 = 本机电脑名（老程序口径）
        Assert.Equal("MES-01", request.FixtureId);
        Assert.Equal(Environment.MachineName, request.ComputerId);
        Assert.NotEqual(request.ComputerId, request.FixtureId);
    }

    [Fact]
    public void Map_DeviceNameNotConfigured_FixtureIdFallsBackToMachineName()
    {
        using ConfigManager manager = CreateManager();
        MesTestUploadMapper mapper = new(manager);

        MesTestUploadRequest request = mapper.Map(NewPayload(overallOk: true));

        Assert.Equal(Environment.MachineName, request.FixtureId);
        Assert.Equal(Environment.MachineName, request.ComputerId);
    }

    [Fact]
    public void Map_ResultAndSn_KeepExistingContract()
    {
        using ConfigManager manager = CreateManager();
        MesTestUploadMapper mapper = new(manager);

        MesTestUploadRequest pass = mapper.Map(NewPayload(overallOk: true));
        MesTestUploadRequest fail = mapper.Map(NewPayload(overallOk: false));

        Assert.Equal("SN-20240101-001", pass.ProductId);
        Assert.Equal("Pass", pass.TestResult);
        Assert.Equal("Fail", fail.TestResult);
    }
}

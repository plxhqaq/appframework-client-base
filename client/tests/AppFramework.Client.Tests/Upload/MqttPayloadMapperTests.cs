using AppFramework.Communication.Mqtt;
using AppFramework.Communication.Mqtt.Models;
using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Upload;

/// <summary>
/// <see cref="MqttPayloadMapper"/> 的通道化映射：对齐老程序
/// （CommonDisplacementForceTest MqttUploadManager）中「标准 / 动力」两套各自持有
/// device_id / device_type / stationcode 的做法。
/// 为什么值得测：改造前两通道共用一条报文且 device_type、ip_address 恒空，
/// 现场 MQTT 平台按 device_id 区分设备，串号会直接把数据记到别的设备上。
/// </summary>
public sealed class MqttPayloadMapperTests : IDisposable
{
    private readonly string _baseDir;

    public MqttPayloadMapperTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "appfw-mqtt-mapper-tests", Guid.NewGuid().ToString("N"));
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

    private static TestResultUploadPayload NewPayload(string stationNumber = "1#工位") => new()
    {
        OverallOk = true,
        SerialNumber = "SN-20240101-001",
        StationNumber = stationNumber,
        StationName = "耐压工位",
        FinishedAt = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(8)),
        Items =
        [
            new UploadTestItem { ItemName = "voltage", Value = 1500.5, IsOk = true },
            new UploadTestItem { ItemName = "leakage", Value = 0.42, IsOk = false },
        ],
    };

    [Fact]
    public void Map_StandardChannel_UsesStandardDeviceIdentity()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new MqttSettings
        {
            StandardDeviceId = "DEV-STD-01",
            StandardDeviceType = "耐压测试机",
            StandardStationCode = "P01-01",
            DongliDeviceId = "DEV-DL-01",
            DongliDeviceType = "伺服压机",
            DongliStationCode = "P02-02",
        });
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Standard);

        MqttPayload payload = mapper.Map(NewPayload());

        Assert.Equal("DEV-STD-01", payload.Body.DeviceId);
        Assert.Equal("耐压测试机", payload.Body.DeviceType);
        Assert.Equal("P01-01", payload.Header.StationCode);
    }

    [Fact]
    public void Map_DongliChannel_UsesDongliDeviceIdentity()
    {
        using ConfigManager manager = CreateManager();
        manager.Set(new MqttSettings
        {
            StandardDeviceId = "DEV-STD-01",
            StandardDeviceType = "耐压测试机",
            StandardStationCode = "P01-01",
            DongliDeviceId = "DEV-DL-01",
            DongliDeviceType = "伺服压机",
            DongliStationCode = "P02-02",
        });
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Dongli);

        MqttPayload payload = mapper.Map(NewPayload());

        // 同一份 payload 走两条通道必须得到两套设备标识，不能串号
        Assert.Equal("DEV-DL-01", payload.Body.DeviceId);
        Assert.Equal("伺服压机", payload.Body.DeviceType);
        Assert.Equal("P02-02", payload.Header.StationCode);
    }

    [Fact]
    public void Map_DeviceIdNotConfigured_FallsBackToMachineName()
    {
        using ConfigManager manager = CreateManager();
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Standard);

        MqttPayload payload = mapper.Map(NewPayload());

        // 设备标识只有通道页一处配置：未配置时回退机器名，不再有「通用设置」里的第二份兜底
        Assert.Equal(Environment.MachineName, payload.Body.DeviceId);
    }

    [Fact]
    public void Map_StationCodeNotConfigured_FallsBackToStationNumber()
    {
        using ConfigManager manager = CreateManager();
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Dongli);

        MqttPayload payload = mapper.Map(NewPayload(stationNumber: "3#工位"));

        Assert.Equal("3#工位", payload.Header.StationCode);
    }

    [Fact]
    public void Map_ItemsTurnIntoParametersWithPerItemResult()
    {
        using ConfigManager manager = CreateManager();
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Standard);

        MqttPayload payload = mapper.Map(NewPayload());

        // 测试项 2 条 + 报尾时间戳参数 1 条（对齐老程序 SendDongliMqttData）
        Assert.Equal(3, payload.Body.Parameters.Count);
        Assert.Equal("voltage", payload.Body.Parameters[0].ParamKey);
        Assert.Equal(1500.5d, payload.Body.Parameters[0].ParamValue);
        Assert.Equal("PASS", payload.Body.Parameters[0].TestResults);
        Assert.Equal("leakage", payload.Body.Parameters[1].ParamKey);
        Assert.Equal("FAIL", payload.Body.Parameters[1].TestResults);
        Assert.Equal("PASS", payload.Header.TestResults);
    }

    [Fact]
    public void Map_AppendsSendTimestampParameterAndMachindata()
    {
        using ConfigManager manager = CreateManager();
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Standard);

        MqttPayload payload = mapper.Map(NewPayload());
        double expectedMs = new DateTimeOffset(2024, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        MqttParameter tail = payload.Body.Parameters[^1];

        // 报尾时间戳参数：现场平台按 param_key=SendTimeStampMs 对齐设备时钟，
        // 缺这一条会把「最后一条测试项」误当成时间戳，整轮数据时间全部偏移。
        Assert.Equal("SendTimeStampMs", tail.ParamKey);
        // ParamValue 是 object?（param_value 允许字符串/数值）：按数值比较，不关心装箱的是 long 还是 double
        Assert.Equal(expectedMs, Convert.ToDouble(tail.ParamValue, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("2024-01-02_03:04:05.678", tail.ParamStr);
        Assert.Equal(0d, Convert.ToDouble(tail.MinThreshold, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0d, Convert.ToDouble(tail.MaxThreshold, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, tail.TestResults);
        Assert.Equal("0", tail.ElapsedMs);
        Assert.Equal("SendTimeStampMs", tail.Remark);

        // machindata 与报尾参数同源（同一毫秒），不给平台留两套时钟
        Assert.Equal(expectedMs.ToString("F0"), payload.Body.Machindata["sendtimestamp_ms"]);
        Assert.Equal("0.000", payload.Body.Machindata["elapsed_ms"]);
    }

    [Fact]
    public void Map_IpAddressFilledFromHostOrEmpty()
    {
        using ConfigManager manager = CreateManager();
        MqttPayloadMapper mapper = new(manager, MqttPayloadChannel.Standard);

        MqttPayload payload = mapper.Map(NewPayload());

        // 取不到网卡时允许为空串，但不允许 null
        Assert.NotNull(payload.Body.IpAddress);
    }
}

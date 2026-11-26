using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// 安装期分支裁剪对硬件配置段的生效范围（需求：裁掉的硬件不再初始化创建、设置页整页隐藏）。
/// 契约：<see cref="VersionBranchHardwareFilter"/> 按 <see cref="VersionBranchSettings.EnabledHardwareIds"/>
/// 过滤采集器/PLC/扫码枪/仪器四段实例（匹配 TypeId，忽略大小写），工位段原样保留；
/// 聚合门面 <c>ReadHardware</c> 是唯一出口，故引导/编排/设置页看到同一份裁剪结果；
/// 空集合 = 不裁剪（返回原对象）；「恢复默认」在裁剪分支下不得把出厂默认的 FY072/ModbusTcp 幽灵条目落盘。
///
/// 手法（镜像 InstallerBranchSelectionTests）：目录隔离的真实 ConfigManager 作配置探针，
/// 纯函数部分直接构造聚合 DTO 断言。
/// </summary>
public sealed class VersionBranchHardwareFilterTests : IDisposable
{
    private readonly string _configDir =
        Path.Combine(Path.GetTempPath(), "appfw-branch-hw-filter", Guid.NewGuid().ToString("N"));

    private readonly ConfigManager _config;

    public VersionBranchHardwareFilterTests()
    {
        Directory.CreateDirectory(_configDir);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _configDir,
            EnableFileWatcher = false,
        });
    }

    public void Dispose()
    {
        _config.Dispose();

        try
        {
            if (Directory.Exists(_configDir))
            {
                Directory.Delete(_configDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }

    // ===== 纯函数：hipot 集合只保留仪器与扫码枪，裁掉采集器/PLC =====

    [Fact]
    public void Apply_HipotHardwareIds_DropsCollectorsAndPlcsKeepsInstrumentsAndScanners()
    {
        HardwareSettings hardware = new()
        {
            StationCount = 2,
            Collectors = [new CollectorConfig { Name = "采集器-1", TypeId = HardwareDeviceTypes.Fy072 }],
            Plcs = [new PlcConnectionConfig { Name = "ModbusTcpPlc", TypeId = HardwareDeviceTypes.ModbusTcp }],
            Scanners = [new ScanInstanceConfig { Name = "Scanner1", TypeId = HardwareDeviceTypes.ScanSerial }],
            Instruments = [new InstrumentInstanceConfig { Name = "TH9110-1", TypeId = HardwareDeviceTypes.TH9110 }],
            Stations =
            [
                new StationHardwareConfig { StationName = "工位1", CollectorName = "采集器-1", PlcName = "ModbusTcpPlc" },
                new StationHardwareConfig { StationName = "工位2" },
            ],
        };
        VersionBranchSettings branch = new()
        {
            CurrentBranch = "hipot",
            EnabledHardwareIds = [HardwareDeviceTypes.TH9110, HardwareDeviceTypes.ScanSerial],
        };

        HardwareSettings filtered = VersionBranchHardwareFilter.Apply(hardware, branch);

        Assert.Empty(filtered.Collectors);
        Assert.Empty(filtered.Plcs);
        Assert.Single(filtered.Scanners);
        Assert.Single(filtered.Instruments);
        // 工位段原样保留（引用由规范化器按设备清单回退为空，不在配置层改写）
        Assert.Equal(2, filtered.StationCount);
        Assert.Equal(2, filtered.Stations.Count);
        Assert.Equal("采集器-1", filtered.Stations[0].CollectorName);
        // 原对象不被就地改写
        Assert.Single(hardware.Collectors);
        Assert.Single(hardware.Plcs);
    }

    // ===== 纯函数：空集合 = 不裁剪，返回原对象（不分配、不漂序） =====

    [Fact]
    public void Apply_WithoutHardwareFilter_ReturnsSameInstance()
    {
        HardwareSettings hardware = new();

        Assert.Same(hardware, VersionBranchHardwareFilter.Apply(hardware, null));
        Assert.Same(hardware, VersionBranchHardwareFilter.Apply(hardware, new VersionBranchSettings()));
    }

    // ===== 纯函数：TypeId 匹配忽略大小写（配置由手工/旧版本写入时大小写可能不一致） =====

    [Fact]
    public void Apply_TypeIdMatchIsCaseInsensitive()
    {
        HardwareSettings hardware = new()
        {
            Collectors = [new CollectorConfig { Name = "C1", TypeId = "fy072" }],
            Plcs = [new PlcConnectionConfig { Name = "P1", TypeId = "MODBUSTCP" }],
        };
        VersionBranchSettings branch = new() { EnabledHardwareIds = ["FY072", "ModbusTcp"] };

        HardwareSettings filtered = VersionBranchHardwareFilter.Apply(hardware, branch);

        Assert.Single(filtered.Collectors);
        Assert.Single(filtered.Plcs);
    }

    // ===== 聚合门面：ReadHardware 统一应用分支过滤（引导/编排/设置页同一口径） =====

    [Fact]
    public void ReadHardware_AppliesInstallerBranchFilter()
    {
        _config.Set(new VersionBranchSettings
        {
            CurrentBranch = "hipot",
            EnabledHardwareIds = [HardwareDeviceTypes.TH9110, HardwareDeviceTypes.ScanSerial],
        });
        _config.Update<CollectorSettings>(section =>
            section.Collectors = [new CollectorConfig { Name = "采集器-1", TypeId = HardwareDeviceTypes.Fy072 }]);
        _config.Update<PlcSettings>(section =>
            section.Plcs = [new PlcConnectionConfig { Name = "ModbusTcpPlc", TypeId = HardwareDeviceTypes.ModbusTcp }]);
        _config.Update<ScanSettings>(section =>
            section.Scanners = [new ScanInstanceConfig { Name = "Scanner1", TypeId = HardwareDeviceTypes.ScanSerial }]);
        _config.Update<InstrumentSettings>(section =>
            section.Instruments = [new InstrumentInstanceConfig { Name = "TH9110-1", TypeId = HardwareDeviceTypes.TH9110 }]);

        HardwareSettings hardware = _config.ReadHardware();

        Assert.Empty(hardware.Collectors);
        Assert.Empty(hardware.Plcs);
        Assert.Single(hardware.Scanners);
        Assert.Single(hardware.Instruments);
    }

    // ===== 「恢复默认」：裁剪分支下不把出厂默认的采集器/PLC 写回磁盘 =====

    [Fact]
    public void ResetHardware_TrimmedBranch_DoesNotSeedCollectorAndPlcDefaultsToDisk()
    {
        _config.Set(new VersionBranchSettings
        {
            CurrentBranch = "hipot",
            EnabledHardwareIds = [HardwareDeviceTypes.TH9110, HardwareDeviceTypes.ScanSerial],
        });

        HardwareSettings reset = _config.ResetHardware();

        Assert.Empty(reset.Collectors);
        Assert.Empty(reset.Plcs);
        // 落盘内容同样为空：否则被裁硬件会以幽灵配置残留，切回全量分支时突然出现
        Assert.Empty(_config.Get<CollectorSettings>().Collectors);
        Assert.Empty(_config.Get<PlcSettings>().Plcs);
        // 工位段仍按默认重置（引用由规范化器回退为空）
        Assert.Equal(1, _config.Get<StationSettings>().StationCount);
    }

    // ===== 首启播种：裁剪分支不再把出厂默认采集器/PLC 写进磁盘 =====

    [Fact]
    public void Seeder_FreshTrimmedBranch_WritesEmptyCollectorAndPlcSections()
    {
        _config.Set(new VersionBranchSettings
        {
            CurrentBranch = "hipot",
            EnabledHardwareIds = [HardwareDeviceTypes.TH9110, HardwareDeviceTypes.ScanSerial],
        });

        TrimmedHardwareConfigSeeder.ApplyOnce(_config);

        Assert.True(File.Exists(_config.GetFilePath<CollectorSettings>()));
        Assert.True(File.Exists(_config.GetFilePath<PlcSettings>()));
        Assert.Empty(_config.Get<CollectorSettings>().Collectors);
        Assert.Empty(_config.Get<PlcSettings>().Plcs);
    }

    [Fact]
    public void Seeder_FullBranch_DoesNotCreateSections()
    {
        _config.Set(new VersionBranchSettings { CurrentBranch = "full", EnabledHardwareIds = [] });

        TrimmedHardwareConfigSeeder.ApplyOnce(_config);

        Assert.False(File.Exists(_config.GetFilePath<CollectorSettings>()));
        Assert.False(File.Exists(_config.GetFilePath<PlcSettings>()));
    }

    [Fact]
    public void Seeder_ExistingCollectorConfig_IsNotOverwritten()
    {
        _config.Set(new VersionBranchSettings
        {
            CurrentBranch = "hipot",
            EnabledHardwareIds = [HardwareDeviceTypes.TH9110],
        });
        _config.Update<CollectorSettings>(section =>
            section.Collectors = [new CollectorConfig { Name = "保留的采集器", TypeId = HardwareDeviceTypes.Fy072 }]);

        TrimmedHardwareConfigSeeder.ApplyOnce(_config);

        Assert.Single(_config.Get<CollectorSettings>().Collectors);
    }
}

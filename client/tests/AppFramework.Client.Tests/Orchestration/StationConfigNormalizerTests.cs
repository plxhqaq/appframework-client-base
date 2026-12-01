using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 工位配置规范化器 <see cref="StationConfigNormalizer"/> 的纯逻辑护栏（G5-4 拆分自
/// <see cref="StationOrchestrator"/> 的「配置规范化/通道绑定/PLC 名解析」职责，internal 经 InternalsVisibleTo 开放）。
///
/// 这些回退/派生规则此前内联在 god-class 里无独立测试覆盖。拆分即回归风险点，故先钉住行为再搬移：
/// 用例逐条固化「工位名/PLC/仪器名解析、通道规范 Id 化与补足、通道绑定回退与跳过、工位列表补齐」的既有语义，
/// 保证拆分前后逐字等价（行为中性）。全部为纯函数、不触碰硬件/DI/运行时，属本地确定性单测。
/// </summary>
public sealed class StationConfigNormalizerTests
{
    private static FakeCollectorPluginDescriptor Descriptor(string typeId, params string[] channelIds)
        => new(typeId, channelIds);

    // ---- ResolveStationName ----

    [Fact]
    public void ResolveStationName_BlankFallsBackToIndexedDefault()
    {
        Assert.Equal("Station3", StationConfigNormalizer.ResolveStationName(new StationHardwareConfig { StationName = "  " }, 3));
        Assert.Equal("Station1", StationConfigNormalizer.ResolveStationName(new StationHardwareConfig { StationName = "" }, 1));
    }

    [Fact]
    public void ResolveStationName_UsesConfiguredNameWhenPresent()
        => Assert.Equal("Line-A", StationConfigNormalizer.ResolveStationName(new StationHardwareConfig { StationName = "Line-A" }, 9));

    // ---- ResolvePlcName ----

    [Fact]
    public void ResolvePlcName_MatchesByNameIgnoringCase()
    {
        List<PlcConnectionConfig> plcs = [new() { Name = "PlcMain" }, new() { Name = "PlcAux" }];
        Assert.Equal("PlcMain", StationConfigNormalizer.ResolvePlcName(new StationHardwareConfig { PlcName = "plcmain" }, plcs));
    }

    [Fact]
    public void ResolvePlcName_UnknownOrEmptyFallsBackToFirst()
    {
        List<PlcConnectionConfig> plcs = [new() { Name = "PlcMain" }, new() { Name = "PlcAux" }];
        Assert.Equal("PlcMain", StationConfigNormalizer.ResolvePlcName(new StationHardwareConfig { PlcName = "NotExist" }, plcs));
        Assert.Equal("PlcMain", StationConfigNormalizer.ResolvePlcName(new StationHardwareConfig { PlcName = "" }, plcs));
    }

    [Fact]
    public void ResolvePlcName_NoPlcsReturnsEmpty()
        => Assert.Equal(string.Empty, StationConfigNormalizer.ResolvePlcName(new StationHardwareConfig { PlcName = "X" }, []));

    // ---- ResolveInstrumentName ----

    [Fact]
    public void ResolveInstrumentName_MatchesByNameIgnoringCase()
    {
        List<InstrumentInstanceConfig> instruments = [new() { Name = "TH9110-1" }, new() { Name = "TH9110-2" }];
        Assert.Equal(
            "TH9110-2",
            StationConfigNormalizer.ResolveInstrumentName(new StationHardwareConfig { InstrumentName = "th9110-2" }, instruments));
    }

    [Fact]
    public void ResolveInstrumentName_UnknownOrEmptyFallsBackToFirst()
    {
        List<InstrumentInstanceConfig> instruments = [new() { Name = "TH9110-1" }, new() { Name = "TH9110-2" }];
        Assert.Equal(
            "TH9110-1",
            StationConfigNormalizer.ResolveInstrumentName(new StationHardwareConfig { InstrumentName = "NotExist" }, instruments));
        Assert.Equal(
            "TH9110-1",
            StationConfigNormalizer.ResolveInstrumentName(new StationHardwareConfig { InstrumentName = "" }, instruments));
    }

    [Fact]
    public void ResolveInstrumentName_NoInstrumentsReturnsEmpty()
        => Assert.Equal(string.Empty, StationConfigNormalizer.ResolveInstrumentName(new StationHardwareConfig { InstrumentName = "X" }, []));

    // ---- ResolveAndroidDeviceName ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void ShowsAndroidDevice_RequiresNonBlankExplicitWhitelist(string? typeId)
    {
        IReadOnlyList<string>? allowedTypeIds = typeId switch
        {
            null => null,
            "" => Array.Empty<string>(),
            _ => [typeId],
        };
        ModuleCapabilities capabilities = new() { AllowedAndroidDeviceTypeIds = allowedTypeIds };

        Assert.False(capabilities.ShowsAndroidDevice);
        Assert.Equal(string.Empty, StationConfigNormalizer.ResolveAndroidDeviceName(
            new StationHardwareConfig { AndroidDeviceName = "Android-1" },
            [new() { Name = "Android-1" }],
            capabilities));
    }

    [Fact]
    public void ResolveAndroidDeviceName_MatchesExplicitNameAndAllowedTypeIgnoringCase()
    {
        List<AndroidDeviceInstanceConfig> devices =
            [new() { Name = "Android-1" }, new() { Name = "Android-2" }];

        Assert.Equal("Android-2", StationConfigNormalizer.ResolveAndroidDeviceName(
            new StationHardwareConfig { AndroidDeviceName = "android-2" }, devices, AndroidModule()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("NotExist")]
    public void ResolveAndroidDeviceName_EmptyOrUnknownNeverFallsBackToFirst(string configuredName)
    {
        List<AndroidDeviceInstanceConfig> devices =
            [new() { Name = "Android-1" }, new() { Name = "Android-2" }];

        Assert.Equal(string.Empty, StationConfigNormalizer.ResolveAndroidDeviceName(
            new StationHardwareConfig { AndroidDeviceName = configuredName }, devices, AndroidModule()));
    }

    [Fact]
    public void ResolveAndroidDeviceName_TypeNotAllowedReturnsEmptyInsteadOfAnotherDevice()
    {
        List<AndroidDeviceInstanceConfig> devices =
        [
            new() { Name = "Other-1", TypeId = "OtherAndroid" },
            new() { Name = "Android-1", TypeId = HardwareDeviceTypes.AdbAndroid },
        ];

        Assert.Equal(string.Empty, StationConfigNormalizer.ResolveAndroidDeviceName(
            new StationHardwareConfig { AndroidDeviceName = "Other-1" }, devices, AndroidModule()));
    }

    [Fact]
    public void NormalizeStationConfigs_KeepsExplicitAndroidReference()
    {
        var normalizer = new StationConfigNormalizer([], moduleId =>
            moduleId == "RightWiper" ? AndroidModule() : null);
        HardwareSettings hardware = new()
        {
            AndroidDevices = [new() { Name = "Android-1" }, new() { Name = "Android-2" }],
            Stations = [new() { ModuleId = "RightWiper", AndroidDeviceName = "Android-2" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        Assert.Equal("Android-2", result[0].AndroidDeviceName);
    }

    [Theory]
    [InlineData("Renamed-1")]
    [InlineData("Deleted-1")]
    [InlineData("ChangedType-1")]
    public void NormalizeStationConfigs_InvalidAndroidReferenceAfterRenameDeleteOrTypeChangeClearsBinding(string deviceName)
    {
        var normalizer = new StationConfigNormalizer([], moduleId =>
            moduleId == "RightWiper" ? AndroidModule() : null);
        HardwareSettings hardware = new()
        {
            AndroidDevices =
            [
                new() { Name = deviceName, TypeId = deviceName == "ChangedType-1" ? "OtherAndroid" : HardwareDeviceTypes.AdbAndroid },
                new() { Name = "Android-2" },
            ],
            Stations = [new() { ModuleId = "RightWiper", AndroidDeviceName = "Android-1" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        Assert.Equal(string.Empty, result[0].AndroidDeviceName);
    }

    [Fact]
    public void NormalizeStationConfigs_OrdinaryModuleClearsResidualAndroidReference()
    {
        var normalizer = new StationConfigNormalizer([], moduleId =>
            moduleId == "RightWiper" ? AndroidModule() : null);
        HardwareSettings hardware = new()
        {
            AndroidDevices = [new() { Name = "Android-1" }],
            Stations = [new() { ModuleId = "Torque", AndroidDeviceName = "Android-1" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        Assert.Equal(string.Empty, result[0].AndroidDeviceName);
    }

    private static ModuleCapabilities AndroidModule() => new()
    {
        AllowedAndroidDeviceTypeIds = [HardwareDeviceTypes.AdbAndroid],
    };

    // ---- ResolveChannels ----

    [Fact]
    public void ResolveChannels_CanonicalizesSelectedIgnoringCaseAndDedups()
    {
        ICollectorPluginDescriptor descriptor = Descriptor("FY072", "Encoder", "Weight", "Temp");
        // 选择项大小写漂移 + 重复：应规范为描述符 Id 且去重
        List<string> result = StationConfigNormalizer.ResolveChannels(["encoder", "ENCODER", "Weight"], descriptor);
        Assert.Equal(["Encoder", "Weight"], result);
    }

    [Fact]
    public void ResolveChannels_FillsToTwoFromDescriptorOrderSkippingSelected()
    {
        ICollectorPluginDescriptor descriptor = Descriptor("FY072", "Encoder", "Weight", "Temp");
        // 仅选 1 个（且不在描述符前 2）：从描述符顺序补足至 2，跳过已选
        List<string> result = StationConfigNormalizer.ResolveChannels(["Temp"], descriptor);
        Assert.Equal(["Temp", "Encoder"], result);
    }

    [Fact]
    public void ResolveChannels_EmptySelectionTakesFirstTwoInOrder()
    {
        ICollectorPluginDescriptor descriptor = Descriptor("FY072", "Encoder", "Weight", "Temp");
        Assert.Equal(["Encoder", "Weight"], StationConfigNormalizer.ResolveChannels(null, descriptor));
        Assert.Equal(["Encoder", "Weight"], StationConfigNormalizer.ResolveChannels([], descriptor));
    }

    [Fact]
    public void ResolveChannels_DescriptorWithFewerThanTwoReturnsActualCount()
    {
        // 描述符本身仅 1 通道：不虚构，返回实际数量（由调用方判定是否跳过绑定）
        ICollectorPluginDescriptor descriptor = Descriptor("C2A4", "Only");
        Assert.Equal(["Only"], StationConfigNormalizer.ResolveChannels(["bogus"], descriptor));
    }

    [Fact]
    public void ResolveChannels_OrdersEncoderBeforeAnalog_WhenDescriptorDeclaresAnalogFirst()
    {
        // C2A4 描述符把模拟量排在编码器之前：按描述符/勾选顺序落地会把扭矩送进
        // X 主轴、角度送进 Y 力值（图表数据与轴单位同时互换），故须按物理量类别重排
        ICollectorPluginDescriptor descriptor = C2A4Descriptor();

        Assert.Equal(["Encoder0", "Analog0"],
            StationConfigNormalizer.ResolveChannels(["Analog0", "Encoder0"], descriptor));
    }

    [Fact]
    public void ResolveChannels_EmptySelectionPrefersEncoderAndAnalogPair()
    {
        ICollectorPluginDescriptor descriptor = C2A4Descriptor();

        // 补足不再是描述符前 2 个（两路模拟量），而是补成「编码器 + 模拟量」一对
        Assert.Equal(["Encoder0", "Analog0"], StationConfigNormalizer.ResolveChannels([], descriptor));
    }

    [Fact]
    public void ResolveChannels_FillsMissingEncoderInsteadOfSecondAnalog()
    {
        ICollectorPluginDescriptor descriptor = C2A4Descriptor();

        // 只勾了模拟量：补的是编码器（X 主轴），而不是描述符顺序上的第二路模拟量
        Assert.Equal(["Encoder0", "Analog1"], StationConfigNormalizer.ResolveChannels(["Analog1"], descriptor));
    }

    /// <summary>C2A4 形制的描述符：4 路模拟量在前、2 路编码器在后（X/Y 错配的复现基础）</summary>
    private static ICollectorPluginDescriptor C2A4Descriptor()
        => FakeCollectorPluginDescriptor.Physical("C2A4",
            ("Analog0", ChannelQuantity.Analog),
            ("Analog1", ChannelQuantity.Analog),
            ("Encoder0", ChannelQuantity.Encoder),
            ("Encoder1", ChannelQuantity.Encoder));

    // ---- BuildBinding ----

    [Fact]
    public void BuildBinding_NoCollectorsReturnsNull()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        Assert.Null(normalizer.BuildBinding(new StationHardwareConfig { StationName = "S1" }, []));
    }

    [Fact]
    public void BuildBinding_CollectorTypeWithoutDescriptorReturnsNull()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        List<CollectorConfig> collectors = [new() { Name = "C1", TypeId = "UNKNOWN" }];
        Assert.Null(normalizer.BuildBinding(new StationHardwareConfig { StationName = "S1", CollectorName = "C1" }, collectors));
    }

    [Fact]
    public void BuildBinding_DescriptorWithInsufficientChannelsReturnsNull()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("C2A4", "Only")]);
        List<CollectorConfig> collectors = [new() { Name = "C1", TypeId = "C2A4" }];
        Assert.Null(normalizer.BuildBinding(new StationHardwareConfig { StationName = "S1", CollectorName = "C1" }, collectors));
    }

    [Fact]
    public void BuildBinding_EmptyCollectorNameFallsBackToFirstAndResolvesChannels()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight", "Temp")]);
        List<CollectorConfig> collectors = [new() { Name = "C1", TypeId = "FY072" }, new() { Name = "C2", TypeId = "FY072" }];
        StationCollectorBinding? binding = normalizer.BuildBinding(
            new StationHardwareConfig { StationName = "S1", CollectorName = "" }, collectors);
        Assert.NotNull(binding);
        Assert.Equal("C1", binding!.CollectorName);
        Assert.Equal("FY072", binding.CollectorTypeId);
        Assert.Equal(["Encoder", "Weight"], binding.Channels);
    }

    // ---- NormalizeStationConfigs ----

    [Fact]
    public void NormalizeStationConfigs_PadsMissingStationsWithDefaults()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Stations = [new() { StationName = "S1" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 3);

        Assert.Equal(3, result.Count);
        Assert.Equal("S1", result[0].StationName);
        Assert.Equal("Station2", result[1].StationName);
        Assert.Equal("Station3", result[2].StationName);
    }

    [Fact]
    public void NormalizeStationConfigs_FillsDefaultCollectorAndPlcReferences()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Stations = [new() { StationName = "S1", CollectorName = "Ghost", PlcName = "Ghost" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        // 无效采集器/PLC 引用 → 回退第一个实例；通道按描述符默认补足
        Assert.Equal("C1", result[0].CollectorName);
        Assert.Equal("PlcMain", result[0].PlcName);
        Assert.Equal(["Encoder", "Weight"], result[0].Channels);
    }

    [Fact]
    public void NormalizeStationConfigs_TruncatesWhenMoreConfiguredThanCount()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Stations = [new() { StationName = "S1" }, new() { StationName = "S2" }, new() { StationName = "S3" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 2);

        Assert.Equal(2, result.Count);
        Assert.Equal(["S1", "S2"], result.Select(s => s.StationName));
    }

    [Fact]
    public void NormalizeStationConfigs_FillsDefaultInstrumentReference()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Instruments = [new() { Name = "TH9110-1" }],
            Stations = [new() { StationName = "S1", InstrumentName = "Ghost" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        // 无效仪器引用 → 回退第一个实例
        Assert.Equal("TH9110-1", result[0].InstrumentName);
    }

    [Fact]
    public void NormalizeStationConfigs_KeepsValidInstrumentReference()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Instruments = [new() { Name = "TH9110-1" }, new() { Name = "TH9110-2" }],
            Stations = [new() { StationName = "S1", InstrumentName = "TH9110-2" }],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 1);

        // 有效仪器引用保留不覆盖
        Assert.Equal("TH9110-2", result[0].InstrumentName);
    }

    /// <summary>
    /// 回归：切换工位测试类型（如扭力 → 绝缘耐压）后，旧模块残留的采集器/PLC 绑定不得被回退规则复活。
    /// 现场症结：耐压工位不使用采集器，但 BuildBinding/FillStationDefaults 回退到首个采集器，
    /// 导致其换算参数以「采集器|通道」为键覆盖真正使用该硬件的其他工位。
    /// </summary>
    [Fact]
    public void BuildBinding_ModuleWithoutCollectorDoesNotResurrectResidualBinding()
    {
        var normalizer = new StationConfigNormalizer([Descriptor("FY072", "Encoder", "Weight")]);
        List<CollectorConfig> collectors = [new() { Name = "C1", TypeId = "FY072" }];
        StationHardwareConfig config = new() { StationName = "S2", CollectorName = "C1", Channels = ["Encoder", "Weight"] };

        Assert.Null(normalizer.BuildBinding(config, collectors, ModuleWithoutCollector()));

        // 未注入能力（旧调用方）仍保持原有回退语义
        Assert.NotNull(normalizer.BuildBinding(config, collectors));
    }

    [Fact]
    public void BuildBinding_FiltersCollectorsByAllowedTypes()
    {
        var normalizer = new StationConfigNormalizer(
            [Descriptor("FY072", "Encoder", "Weight"), Descriptor("C2A4", "Encoder0", "Analog0")]);
        List<CollectorConfig> collectors = [new() { Name = "C1", TypeId = "FY072" }, new() { Name = "C2", TypeId = "C2A4" }];
        StationHardwareConfig config = new() { StationName = "S1", CollectorName = "C1" };

        // 引用的类型不被允许时，只在允许类型内回退（C1/FY072 → C2/C2A4），不保留非法绑定
        StationCollectorBinding? binding = normalizer.BuildBinding(config, collectors, CollectorOnly("C2A4"));
        Assert.NotNull(binding);
        Assert.Equal("C2", binding!.CollectorName);
        Assert.Equal("C2A4", binding.CollectorTypeId);
    }

    [Fact]
    public void ResolvePlcName_ModuleWithoutPlcReturnsEmpty()
    {
        List<PlcConnectionConfig> plcs = [new() { Name = "PlcMain" }];
        StationHardwareConfig config = new() { PlcName = "PlcMain" };

        Assert.Equal(string.Empty, StationConfigNormalizer.ResolvePlcName(config, plcs, ModuleWithoutCollector()));
        Assert.Equal("PlcMain", StationConfigNormalizer.ResolvePlcName(config, plcs));
    }

    [Fact]
    public void ResolveInstrumentName_FiltersByAllowedTypesInsteadOfFallingBackToFirst()
    {
        List<InstrumentInstanceConfig> instruments =
            [new() { Name = "Other-1", TypeId = "OTHER" }, new() { Name = "TH9110-1", TypeId = "TH9110" }];
        StationHardwareConfig config = new() { InstrumentName = "Other-1" };

        ModuleCapabilities hipot = new()
        {
            AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TH9110" },
        };

        // 引用的仪器类型不被允许 → 只在允许类型内回退，而不是取首个实例 Other-1
        Assert.Equal("TH9110-1", StationConfigNormalizer.ResolveInstrumentName(config, instruments, hipot));
    }

    [Fact]
    public void NormalizeStationConfigs_ClearsResidualBindingsForModuleWithoutHardware()
    {
        var normalizer = new StationConfigNormalizer(
            [Descriptor("FY072", "Encoder", "Weight")],
            moduleId => string.Equals(moduleId, "Hipot", StringComparison.Ordinal)
                ? ModuleWithoutCollector()
                : CollectorOnly("FY072"));
        HardwareSettings hardware = new()
        {
            Collectors = [new() { Name = "C1", TypeId = "FY072" }],
            Plcs = [new() { Name = "PlcMain" }],
            Instruments = [new() { Name = "TH9110-1" }],
            Stations =
            [
                new() { StationName = "S1", ModuleId = "Torque", CollectorName = "C1", Channels = ["Encoder", "Weight"], PlcName = "PlcMain" },
                new() { StationName = "S2", ModuleId = "Hipot", CollectorName = "C1", Channels = ["Encoder", "Weight"], PlcName = "PlcMain" },
            ],
        };

        List<StationHardwareConfig> result = normalizer.NormalizeStationConfigs(hardware, 2);

        // 扭力工位：有效引用保留，不被能力过滤误伤
        Assert.Equal("C1", result[0].CollectorName);
        Assert.Equal(["Encoder", "Weight"], result[0].Channels);
        Assert.Equal("PlcMain", result[0].PlcName);

        // 耐压工位：旧扭力残留绑定被清空，不回退首实例（否则误占 C1/PlcMain）
        Assert.Equal(string.Empty, result[1].CollectorName);
        Assert.Empty(result[1].Channels);
        Assert.Equal(string.Empty, result[1].PlcName);

        // 允许的仪器类型仍按能力回填
        Assert.Equal("TH9110-1", result[1].InstrumentName);
    }

    /// <summary>耐压式能力声明：不使用采集器/PLC，仅允许 TH9110 仪器、无通道角色。</summary>
    private static ModuleCapabilities ModuleWithoutCollector() => new()
    {
        AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedScanTypeIds = null,
        AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TH9110" },
        Channels = [],
    };

    /// <summary>仅允许指定采集器类型且声明 X/Y 通道角色的能力声明。</summary>
    private static ModuleCapabilities CollectorOnly(string collectorTypeId) => new()
    {
        AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { collectorTypeId },
        Channels =
        [
            new ChannelRoleDescriptor("X", "MOD_ChannelRoleX", true),
            new ChannelRoleDescriptor("Y", "MOD_ChannelRoleY", true),
        ],
    };

    /// <summary>最小采集器插件描述符替身：仅提供 TypeId 与通道 Id，其余成员不被规范化逻辑触碰。</summary>
    private sealed class FakeCollectorPluginDescriptor : ICollectorPluginDescriptor
    {
        public FakeCollectorPluginDescriptor(string typeId, params string[] channelIds)
            : this(typeId, channelIds.Select(id => (Id: id, Quantity: ChannelQuantity.Unknown)))
        {
        }

        private FakeCollectorPluginDescriptor(string typeId, IEnumerable<(string Id, ChannelQuantity Quantity)> channels)
        {
            TypeId = typeId;
            Channels = [.. channels.Select(c => new ChannelDescriptor
            {
                Id = c.Id,
                DisplayNameKey = c.Id,
                Quantity = c.Quantity,
            })];
        }

        /// <summary>带物理量类别的替身（验证编码器/模拟量的 X/Y 角色排序）</summary>
        public static FakeCollectorPluginDescriptor Physical(
            string typeId, params (string Id, ChannelQuantity Quantity)[] channels)
            => new(typeId, channels);

        public string TypeId { get; }
        public string DisplayNameKey => "TEST_CollectorPlugin";
        public IReadOnlyList<ChannelDescriptor> Channels { get; }
        public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties => [];

        public IDataCollector CreateCollector(IServiceProvider services, CollectorConfig config)
            => throw new NotSupportedException("规范化逻辑不应创建采集器实例");
    }
}

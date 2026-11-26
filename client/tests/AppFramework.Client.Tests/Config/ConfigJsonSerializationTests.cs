using System.Globalization;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// 配置系统 json 序列化器（H7-C 档：Newtonsoft → System.Text.Json）的**磁盘格式与读回兼容性**行为。
///
/// 为什么值得测：这是本档唯一「会动现场已落盘配置文件」的替换。切换序列化器不会有任何编译错误，
/// 失败方式全是运行期静默退化，且只在升级后第一次保存/读取时暴露：
/// 1) <see cref="CultureInfo"/> 被摊开成对象（STJ 没有 Newtonsoft 的「文化当字符串」内建特例）
///    → 语言设置丢失，且盘上格式变了；
/// 2) <c>CustomSettings.Items</c> 的 <c>object?</c> 值读回成 <c>JsonElement</c> 而不是基元
///    → 所有 <c>GetValue&lt;bool&gt;</c>/<c>GetValue&lt;int&gt;</c> 一律返回默认值（现场表现为开关全是关）；
/// 3) 读侧大小写敏感（Newtonsoft 默认忽略大小写）→ 人工编辑过的文件静默丢值；
/// 4) 若有人把 <c>$type</c> 塞进配置文件 → 绝不能按类型名反射构造（原 None 的安全语义必须保住）。
///
/// 用例一律「先手写迁移前的字节形状，再让当前实现读」，而不是「自己写自己读」：
/// 后者只能证明实现自洽，前者的断言才钉住「升级前落盘的东西升级后照样能用」。
/// json 文案的**形状**（键序、PascalCase、枚举落整数、double 带 .0、反斜杠转义、Culture 落字符串）
/// 取自现场 %LocalAppData%\AppFramework\TestFramework\Config 的真实文件；**取值**刻意避开各属性的
/// 默认值，否则「读回默认」和「读回文件里的值」在断言上无法区分。
/// </summary>
public sealed class ConfigJsonSerializationTests : IDisposable
{
    private readonly string _baseDir;

    public ConfigJsonSerializationTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "appfw-config-json-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);
    }

    private ConfigManager CreateManager(bool indented = true) =>
        new(new ConfigOptions
        {
            BaseDirectory = _baseDir,
            EnableFileWatcher = false,
            BackupCorruptedFile = true,
            Indented = indented,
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
            // 临时目录清理失败不影响测试结论。
        }
    }

    /// <summary>把「迁移前落盘的字节」写到该配置类型对应的文件路径上（只解析路径，不建文件）。</summary>
    private void WriteLegacyBytes<T>(string json) where T : class, new()
    {
        using ConfigManager probe = CreateManager();
        File.WriteAllText(probe.GetFilePath<T>(), json);
    }

    // ===== ① CultureInfo：盘上必须是区域名字符串，且能原样读回 =====

    /// <summary>
    /// 迁移前落盘的 SoftwareSettings.json 里 <c>"Culture": "zh-CN"</c> 是字符串。
    /// 若序列化器把 CultureInfo 摊开成对象，这一行读不出来（CultureInfo 无无参构造）→ 整份配置
    /// 会走「损坏自愈」分支被重置成默认值，用户所有软件设置消失。这是本档最危险的单点。
    /// </summary>
    [Fact]
    public void LegacySoftwareSettings_NewtonsoftBytes_AllFieldsReadBack()
    {
        const string legacy = """
            {
              "Version": 1,
              "MaxLogEntries": 800,
              "IsAutoStart": true,
              "CloseEvent": 2,
              "Culture": "zh-CN",
              "Theme": 3,
              "SaveFilePath": "E:\\现场数据",
              "EnableRealtimeSave": false,
              "FontSizePercentage": 120.5,
              "CorrectionValidDays": 45,
              "PythonPath": "C:\\Python313\\python.exe",
              "MessageChannel": 0,
              "EnableAnimations": false,
              "EnableUnlockDialogOnAlarm": true,
              "EnableUnlockDialogOnOperation": false,
              "OperationUnlockGraceSeconds": 20,
              "DiskWarningThresholdMB": 1024,
              "HistoryRetentionDays": 30,
              "OperationLogRetentionDays": 7,
              "EnableAutoCleanup": true,
              "AutoCleanupMode": 1,
              "EnableResultUpload": true,
              "StandbyPollIntervalMs": 200,
              "改造后不再存在的旧字段": "应被忽略而不是报错"
            }
            """;
        WriteLegacyBytes<SoftwareSettings>(legacy);

        using ConfigManager manager = CreateManager();
        SoftwareSettings settings = manager.Get<SoftwareSettings>();

        // 枚举在老文件里是整数（无类型名），必须仍映射正确
        Assert.Equal(AppCloseEventType.CloseDirectly, settings.CloseEvent);
        Assert.Equal(ThemeTypes.VioletLight, settings.Theme);
        Assert.Equal(AppMessageChannelKind.Growl, settings.MessageChannel);
        Assert.Equal(AutoCleanupMode.Auto, settings.AutoCleanupMode);
        Assert.True(settings.EnableResultUpload);
        Assert.True(settings.EnableAutoCleanup);
        Assert.False(settings.EnableUnlockDialogOnOperation);
        Assert.Equal(800, settings.MaxLogEntries);
        Assert.Equal(200, settings.StandbyPollIntervalMs);
        Assert.Equal(@"E:\现场数据", settings.SaveFilePath);
        Assert.Equal(120.5, settings.FontSizePercentage);
        Assert.Equal(45, settings.CorrectionValidDays);
        Assert.Equal("zh-CN", settings.Culture.Name);
    }

    [Fact]
    public void Culture_RoundTrip_KeepsCultureNameStringOnDisk()
    {
        using (ConfigManager writer = CreateManager())
        {
            writer.Set(new SoftwareSettings { Culture = new CultureInfo("en-US") });
        }

        string raw = File.ReadAllText(Path.Combine(_baseDir, "SoftwareSettings.json"));

        // 断言钉盘上字节而不是内存对象：格式若变了，现场配置文件就会与旧版本程序不兼容
        Assert.Contains("\"Culture\": \"en-US\"", raw);
        Assert.DoesNotContain("DisplayName", raw);
        Assert.DoesNotContain("\"Parent\"", raw);

        using ConfigManager reader = CreateManager();
        Assert.Equal("en-US", reader.Reload<SoftwareSettings>().Culture.Name);
    }

    /// <summary>
    /// 文化名不可用时的两条路径：空串直接退回不变文化；形式非法的名字（ICU 会抛
    /// <see cref="CultureNotFoundException"/>/<see cref="ArgumentException"/>）也不能把异常透出去。
    /// 【为什么不断言“未知名字必退回不变文化”】ICU 对结构合法但未登记的标签（如 xx-ZZ）会
    /// 直接造出一个“能用但不存在”的文化而不抛异常，不同平台全球化模式下一致；
    /// 真正要守住的是“读坏语言设置绝不拖垮整份配置”。
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("not a culture at all")]
    [InlineData("xx-ZZ-not-a-real-culture")]
    public void BadCultureName_DoesNotThrow_NorDragDownTheRestOfTheFile(string cultureName)
    {
        WriteLegacyBytes<SoftwareSettings>(
            "{ \"culture\": \"" + cultureName + "\", \"maxlogentries\": 777 }");

        using ConfigManager manager = CreateManager();
        SoftwareSettings settings = manager.Get<SoftwareSettings>();

        Assert.NotNull(settings.Culture);
        // 整份配置没被当成损坏文件重置：其余键照常
        Assert.Equal(777, settings.MaxLogEntries);
    }

    [Fact]
    public void EmptyCultureName_FallsBackToInvariantCulture()
    {
        WriteLegacyBytes<SoftwareSettings>("""{ "Culture": "" }""");

        using ConfigManager manager = CreateManager();

        Assert.Equal(CultureInfo.InvariantCulture.Name, manager.Get<SoftwareSettings>().Culture.Name);
    }

    // ===== ② object? 值：读回必须是 CLR 基元，而不是 json 包装类型 =====

    /// <summary>
    /// 迁移前落盘的 CustomSettings.json 形状（Newtonsoft + 不写类型名）。
    /// <c>GetValue&lt;bool&gt;</c> 必须命中「已经是目标类型」分支，而不是退化成默认值 ——
    /// 这是「object 值读回类型」是否保持等价的最直接断言。
    /// </summary>
    [Fact]
    public void CustomSettings_PrimitiveValues_ReadBackAsClrPrimitives()
    {
        const string legacy = """
            {
              "Version": 1,
              "Items": {
                "CheckParams": { "Startup": true },
                "Mixed": {
                  "Text": "扭矩",
                  "Count": 12,
                  "Ratio": 1.5,
                  "Off": false,
                  "Nothing": null
                }
              }
            }
            """;
        WriteLegacyBytes<CustomSettings>(legacy);

        using ConfigManager manager = CreateManager();

        Assert.True(manager.GetValue("CheckParams", "Startup", false));
        Assert.Equal("扭矩", manager.GetValue("Mixed", "Text", string.Empty));
        Assert.Equal(12, manager.GetValue("Mixed", "Count", 0));
        Assert.Equal(1.5d, manager.GetValue("Mixed", "Ratio", 0d));
        Assert.False(manager.GetValue("Mixed", "Off", true));
        // 显式 null 读出 null（而不是 ValueKind.Null 的壳）
        Assert.Null(manager.GetValue("Mixed", "Nothing"));

        // 裸 object 出口也必须是基元类型：调用方 (bool)rawValue / rawValue.ToString() 才不会被打破
        Assert.IsType<bool>(manager.GetValue("CheckParams", "Startup"));
        Assert.IsType<long>(manager.GetValue("Mixed", "Count"));
        Assert.IsType<string>(manager.GetValue("Mixed", "Text"));
    }

    /// <summary>
    /// 嵌套对象/数组形态的自定义值：拉平成 <c>Dictionary</c>/<c>List</c>，
    /// 且能按强类型读回（迁移前读成 JObject 时这条路会静默返回默认值）。
    /// </summary>
    [Fact]
    public void CustomSettings_NestedValues_FlattenToClrStructures()
    {
        WriteLegacyBytes<CustomSettings>("""
            {
              "Items": {
                "Section": {
                  "Object": { "Inner": "v", "Num": 3 },
                  "Array": [ "a", "b", 7 ]
                }
              }
            }
            """);

        using ConfigManager manager = CreateManager();

        Dictionary<string, object?> nested = manager.GetValue("Section", "Object", (Dictionary<string, object?>?)null)!;
        Assert.Equal("v", nested["Inner"]);
        Assert.Equal(3L, nested["Num"]);

        List<object?> array = Assert.IsType<List<object?>>(manager.GetValue("Section", "Array"));
        Assert.Equal(new object?[] { "a", "b", 7L }, array);
    }

    [Fact]
    public void CustomSettings_WriteThenReload_RoundTripsThroughDisk()
    {
        using (ConfigManager writer = CreateManager())
        {
            writer.SetValue("Torque", "Enabled", true);
            writer.SetValue("Torque", "Limit", 45.5);
            writer.SetValue("Torque", "Unit", "N·m");
            writer.SetValue("Torque", "Retry", 3);
        }

        using ConfigManager reader = CreateManager();
        Assert.True(reader.GetValue("Torque", "Enabled", false));
        Assert.Equal(45.5, reader.GetValue("Torque", "Limit", 0d));
        Assert.Equal("N·m", reader.GetValue("Torque", "Unit", string.Empty));
        Assert.Equal(3, reader.GetValue("Torque", "Retry", 0));

        string raw = File.ReadAllText(Path.Combine(_baseDir, "CustomSettings.json"));
        Assert.Contains("\"Enabled\": true", raw);
        // 类型名绝不落盘（等价于原 TypeNameHandling.None 的安全语义）
        Assert.DoesNotContain("$type", raw);
    }

    // ===== ③ 安全与兼容性兜底 =====

    /// <summary>
    /// 有人（或恶意配置文件）写 <c>$type</c> 时：既不能按类型名反射构造任何对象，也不能因此让整份配置读失败。
    /// 这是摘掉 <c>ConfigOptions.TypeNameHandling</c> 公开属性后必须仍然成立的约束。
    /// </summary>
    [Fact]
    public void TypeNameInConfigFile_IsNotHonored_AndDoesNotBreakRead()
    {
        WriteLegacyBytes<CustomSettings>("""
            {
              "Items": {
                "Evil": {
                  "Payload": {
                    "$type": "System.IO.FileInfo, System.Private.CoreLib",
                    "Path": "C:\\Windows\\System32\\config\\sam"
                  }
                }
              }
            }
            """);

        using ConfigManager manager = CreateManager();

        // 只当普通 json 对象处理，产出字典而不是 FileInfo；不抛异常、不重置默认
        Dictionary<string, object?> payload = manager.GetValue("Evil", "Payload", (Dictionary<string, object?>?)null)!;
        Assert.Equal("System.IO.FileInfo, System.Private.CoreLib", payload["$type"]);
        Assert.IsNotType<FileInfo>(manager.GetValue("Evil", "Payload"));
    }

    /// <summary>
    /// Newtonsoft 读侧本就忽略大小写（先精确、后不敏感），现场配置文件常被人工编辑。
    /// 切到 STJ 后若丢掉这一条，大小写写错的键会静默回退默认值。
    /// </summary>
    [Fact]
    public void PropertyNames_AreMatchedCaseInsensitively_LikeNewtonsoftDid()
    {
        WriteLegacyBytes<SoftwareSettings>("""
            { "version": 1, "theme": 3, "culture": "en-US", "standbypollintervalms": 250 }
            """);

        using ConfigManager manager = CreateManager();
        SoftwareSettings settings = manager.Get<SoftwareSettings>();

        Assert.Equal(ThemeTypes.VioletLight, settings.Theme);
        Assert.Equal("en-US", settings.Culture.Name);
        Assert.Equal(250, settings.StandbyPollIntervalMs);
        // 文件里没写的键保持属性默认值（而不是被清零或抛异常）
        Assert.Equal(1000, settings.MaxLogEntries);
        Assert.False(settings.EnableAutoCleanup);
    }

    [Fact]
    public void IndentedFalse_WritesSingleLine_WithoutBom()
    {
        using (ConfigManager writer = CreateManager(indented: false))
        {
            writer.Set(new SoftwareSettings { MaxLogEntries = 7 });
        }

        string path = Path.Combine(_baseDir, "SoftwareSettings.json");
        byte[] bytes = File.ReadAllBytes(path);

        // K6：配置文件必须是 UTF8 无 BOM（带 BOM 会让某些现场编辑器/其它读取方解析失败）
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.DoesNotContain(Environment.NewLine, File.ReadAllText(path));

        using ConfigManager reader = CreateManager();
        Assert.Equal(7, reader.Reload<SoftwareSettings>().MaxLogEntries);
    }

    // ===== ④ 切换后必须仍然成立的既有自愈语义（回归门） =====

    [Fact]
    public void CorruptedConfigFile_StillBackupsAndFallsBackToDefault()
    {
        using (ConfigManager manager = CreateManager())
        {
            manager.Set(new SoftwareSettings { MaxLogEntries = 4321 });
        }

        File.WriteAllText(Path.Combine(_baseDir, "SoftwareSettings.json"), "{ 这不是合法 json ");

        using ConfigManager recovery = CreateManager();
        ConfigLoadFailedEventArgs? captured = null;
        recovery.ConfigLoadFailed += (_, e) => captured = e;

        SoftwareSettings result = recovery.Reload<SoftwareSettings>();

        // STJ 抛的是 JsonException（Newtonsoft 是 JsonReaderException），
        // 兜底 catch 的是 Exception，故损坏自愈路径不得因异常类型变化而失效
        Assert.NotNull(captured);
        Assert.Equal(1000, result.MaxLogEntries);
        // 备份名是 {完整文件名}.corrupt-{ts}.bak（即在 .json 后面追加），不是替换扩展名
        Assert.NotEmpty(Directory.GetFiles(_baseDir, "SoftwareSettings.json.corrupt-*.bak"));
    }
}

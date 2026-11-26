using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// M5（媒体顺序元数据化）：安装顺序只信 <c>media/media-order.json</c>（af-media-order/1），
/// 文件名 <c>1_</c>/<c>2_</c> 前缀不参与任何判定；缺清单回退 steps 串行序（旧外置 media 目录）。
/// 锁四件事：①顺序清单解析/未知协议回退；②引擎按清单组件内定序重排媒体步；
/// ③按步判缺介质（组合完整包可只带部分媒体组件，缺失步告警跳过而非硬失败）；
/// ④PythonPackages 步把清单路径与组件键透传给 install_python_packages.ps1。
/// 媒体步用 CopyFile 指向假文本文件执行（真实驱动步不在此测），不触碰注册表/快捷方式/厂商 exe。
/// </summary>
public sealed class MediaOrderEngineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "appfw-mediaorder", Guid.NewGuid().ToString("N"));
    private readonly string _appDir;
    private readonly string _mediaDir;

    public MediaOrderEngineTests()
    {
        _appDir = Path.Combine(_root, "app");
        _mediaDir = Path.Combine(_root, "media");
        Directory.CreateDirectory(_appDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 临时目录清理尽力而为
        }
    }

    // ===== ① 清单解析 =====

    [Fact]
    public void TryLoad_MissingFile_ReturnsNullFallbackToStepsOrder()
    {
        var logger = new InstallerLogger();
        Assert.Null(MediaOrderSnapshot.TryLoad(_mediaDir, logger));
        Assert.Null(MediaOrderSnapshot.TryLoad(null, logger));
    }

    [Fact]
    public void TryLoad_UnknownSchema_WarnsAndReturnsNull()
    {
        WriteFile(Path.Combine(_mediaDir, MediaOrderSnapshot.FileName),
            """{"schema":"af-media-order/9","entries":[]}""");
        var logger = new InstallerLogger();
        List<string> lines = new();
        logger.LineLogged += lines.Add;

        Assert.Null(MediaOrderSnapshot.TryLoad(_mediaDir, logger));
        Assert.Contains(lines, l => l.Contains("回退"));
    }

    [Fact]
    public void TryLoad_ValidSnapshot_RanksPerComponentAndIgnoresUnknownStepIds()
    {
        WriteOrderFile();
        MediaOrderSnapshot? snapshot = MediaOrderSnapshot.TryLoad(_mediaDir, new InstallerLogger());

        Assert.NotNull(snapshot);
        Assert.Equal(0, snapshot!.RankOf("drv_c2a4", "mini_bus"));
        Assert.Equal(1, snapshot.RankOf("DRV_C2A4", "npcap")); // 组件键/步骤 id 不分大小写
        Assert.Equal(-1, snapshot.RankOf("drv_c2a4", "undeclared_step"));
        Assert.Equal(-1, snapshot.RankOf("drv_usb485", "ch341")); // 无 installOrder 的组件不定序
    }

    // ===== ②③ 引擎定序 + 按步缺介质 =====

    [Fact]
    public void Engine_OrderManifest_ReordersMediaStepsWithinComponentSlots()
    {
        // 故意倒序的 steps 数组 + 前缀互换的文件名：顺序只能来自清单，不能来自数组序或 1_/2_ 前缀
        WriteFile(Path.Combine(_mediaDir, "c2a4", "2_Mini Bus.txt"), "mini");
        WriteFile(Path.Combine(_mediaDir, "c2a4", "1_npcap.txt"), "npcap");
        WriteFile(Path.Combine(_mediaDir, "usb", "CH341SER.txt"), "ch341");
        WriteOrderFile();
        // drv_scanner 未随本组合下发：其步骤应「缺介质=告警跳过」，不得硬失败

        List<string> executed = RunEngine(new InstallerLogger());

        Assert.Equal(["mini_bus", "npcap", "ch341", "idmvs", "完成"], executed);
        Assert.Equal("mini", File.ReadAllText(Path.Combine(_appDir, "out_mini_bus.txt")));
        Assert.Equal("npcap", File.ReadAllText(Path.Combine(_appDir, "out_npcap.txt")));
        Assert.False(File.Exists(Path.Combine(_appDir, "out_idmvs.txt"))); // 缺介质步未执行拷贝
    }

    [Fact]
    public void Engine_MissingOrderManifest_FallsBackToStepsSerialOrder()
    {
        WriteFile(Path.Combine(_mediaDir, "c2a4", "2_Mini Bus.txt"), "mini");
        WriteFile(Path.Combine(_mediaDir, "c2a4", "1_npcap.txt"), "npcap");
        WriteFile(Path.Combine(_mediaDir, "usb", "CH341SER.txt"), "ch341");
        // 不写 media-order.json（旧外置 media 目录）

        List<string> executed = RunEngine(new InstallerLogger());

        Assert.Equal(["npcap", "mini_bus", "ch341", "idmvs", "完成"], executed);
    }

    [Fact]
    public void Engine_MediaStepMissing_LogsPerFileWarningNotRootOnly()
    {
        // 组合里只下发了 drv_c2a4 的媒体：其余缺失步的告警必须点名具体缺失文件（旧口径只说「放入 media/」）
        WriteFile(Path.Combine(_mediaDir, "c2a4", "1_npcap.txt"), "npcap");
        WriteFile(Path.Combine(_mediaDir, "c2a4", "2_Mini Bus.txt"), "mini");
        WriteOrderFile();

        var logger = new InstallerLogger();
        List<string> lines = new();
        logger.LineLogged += lines.Add;
        RunEngine(logger);

        Assert.Contains(lines, l => l.Contains("缺少安装介质") && l.Contains("media/usb/CH341SER.txt"));
        Assert.Contains(lines, l => l.Contains("缺少安装介质") && l.Contains("media/scanner/idmvs.txt"));
    }

    // ===== ④ PythonPackages 参数透传 =====

    [Fact]
    public void PythonPackagesStep_PassesMediaOrderFileAndComponentKey()
    {
        string fake = """
            param([string]$PackagesDir,[string]$StatusFile,[string]$MediaOrderFile,[string]$MediaKey)
            Set-Content -LiteralPath $StatusFile -Value 'OK' -Encoding UTF8 -NoNewline
            Set-Content -LiteralPath (Join-Path $PackagesDir 'probe.txt') -Value "$MediaKey|$MediaOrderFile" -Encoding UTF8 -NoNewline
            """;
        string scriptPath = Path.Combine(_mediaDir, "scripts", "fake_python_step.ps1");
        WriteFile(scriptPath, fake);
        string packagesDir = Path.Combine(_mediaDir, "py", "2_pkg");
        Directory.CreateDirectory(packagesDir);
        WriteOrderFile();

        var ctx = CreateContext();
        new PythonPackagesStep().Execute(ctx, new StepDef
        {
            Id = "python_packages",
            Type = "PythonPackages",
            Component = "py",
            DisplayName = "安装 Python 离线包",
            Script = "media/scripts/fake_python_step.ps1",
            PackagesDir = "media/py/2_pkg",
        });

        string probe = File.ReadAllText(Path.Combine(packagesDir, "probe.txt"));
        string[] parts = probe.Split('|');
        Assert.Equal("py", parts[0]);
        Assert.Equal(Path.Combine(_mediaDir, MediaOrderSnapshot.FileName), parts[1]);
    }

    [Fact]
    public void PythonPackagesStep_WithoutMediaOrderFile_OmitsExtraArgs()
    {
        string fake = """
            param([string]$PackagesDir,[string]$StatusFile,[string]$MediaOrderFile,[string]$MediaKey)
            Set-Content -LiteralPath $StatusFile -Value 'OK' -Encoding UTF8 -NoNewline
            Set-Content -LiteralPath (Join-Path $PackagesDir 'probe.txt') -Value "$MediaKey|$MediaOrderFile" -Encoding UTF8 -NoNewline
            """;
        string scriptPath = Path.Combine(_mediaDir, "scripts", "fake_python_step.ps1");
        WriteFile(scriptPath, fake);
        string packagesDir = Path.Combine(_mediaDir, "py", "2_pkg");
        Directory.CreateDirectory(packagesDir);

        new PythonPackagesStep().Execute(CreateContext(), new StepDef
        {
            Id = "python_packages",
            Type = "PythonPackages",
            Component = "py",
            DisplayName = "安装 Python 离线包",
            Script = "media/scripts/fake_python_step.ps1",
            PackagesDir = "media/py/2_pkg",
        });

        Assert.Equal("|", File.ReadAllText(Path.Combine(packagesDir, "probe.txt"))); // 未传清单 → 空参
    }

    // ===== 辅助 =====

    /// <summary>清单里 drv_c2a4 组件的次序与 steps 数组序相反：引擎按清单重排即证明清单优先。</summary>
    private void WriteOrderFile() => WriteFile(Path.Combine(_mediaDir, MediaOrderSnapshot.FileName),
        """
        {"schema":"af-media-order/1","entries":[
          {"mediaKey":"drv_c2a4","manifestHash":"aa","installOrder":["mini_bus","npcap"]},
          {"mediaKey":"py","manifestHash":"bb","installOrder":["python_runtime","python_packages"],"packageOrder":["numpy","scikit_learn"]},
          {"mediaKey":"drv_usb485","manifestHash":"cc","installOrder":[]}
        ]}
        """);

    private InstallManifest TestManifest() => new()
    {
        Steps =
        [
            NewCopyStep("npcap", "drv_c2a4", "media/c2a4/1_npcap.txt"),
            NewCopyStep("mini_bus", "drv_c2a4", "media/c2a4/2_Mini Bus.txt"),
            NewCopyStep("ch341", "drv_usb485", "media/usb/CH341SER.txt"),
            NewCopyStep("idmvs", "drv_scanner", "media/scanner/idmvs.txt"),
        ],
    };

    private static StepDef NewCopyStep(string id, string component, string source) => new()
    {
        Id = id,
        Type = "CopyFile",
        Component = component,
        DisplayName = id,
        Source = source,
        Target = $"{{app}}\\out_{id}.txt",
    };

    /// <summary>按假媒体目录跑一遍引擎，返回进度上报的步骤名序列（含跳过步，上报先于执行判定）。</summary>
    private List<string> RunEngine(InstallerLogger logger)
    {
        InstallContext ctx = new()
        {
            Manifest = TestManifest(),
            Logger = logger,
            Options = CommandLineOptions.Parse([]),
            InstallDirectory = _appDir,
            SourceDirectory = _root,
            WorkDirectory = _root,
            MediaRoot = _mediaDir,
            Version = "1.0.0",
            SetupExePath = Path.Combine(_root, "AppFramework-Setup.exe"),
            UninstallCopyPath = Path.Combine(_appDir, "Uninstall", "Uninstall.exe"),
            SelectedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "drv_c2a4", "drv_usb485", "drv_scanner",
            },
        };

        var executed = new List<string>();
        var progress = new CollectProgress(executed);
        new InstallEngine().Run(ctx, progress);
        return executed;
    }

    private InstallContext CreateContext()
    {
        InstallManifest manifest = TestManifest();
        return new InstallContext
        {
            Manifest = manifest,
            Logger = new InstallerLogger(),
            Options = CommandLineOptions.Parse([]),
            InstallDirectory = _appDir,
            SourceDirectory = _root,
            WorkDirectory = _root,
            MediaRoot = _mediaDir,
            Version = "1.0.0",
            SetupExePath = Path.Combine(_root, "AppFramework-Setup.exe"),
            UninstallCopyPath = Path.Combine(_appDir, "Uninstall", "Uninstall.exe"),
            SelectedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "py" },
        };
    }

    private static void WriteFile(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }

    private sealed class CollectProgress(List<string> sink) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => sink.Add(value.CurrentStep);
    }
}

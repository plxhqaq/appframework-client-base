using System.Text.Json;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// M8：站点级服务器连接配置的安装期落盘。锁三件事：
/// ①没有配置文件时普通安装不受影响；②只合并显式字段，不抹掉用户既有设置；
/// ③AppKey/ApiKey 必须成对，且 API Key 不进入安装器日志。
/// </summary>
public sealed class ServerConnectionStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "appfw-server-config", Guid.NewGuid().ToString("N"));
    private readonly string _target;

    public ServerConnectionStepTests()
    {
        Directory.CreateDirectory(_root);
        _target = Path.Combine(_root, "Config", "ServerConnection.json");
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

    [Fact]
    public void Parse_ReadsCamelCaseAndTrimsValues()
    {
        ServerProvisioning parsed = ServerProvisioning.Parse("""
            {
              "enabled": true,
              "baseUrl": " http://10.1.17.221:8082 ",
              "hubUrl": "http://10.1.17.221:8082/hubs/devices",
              "appKey": " appframework ",
              "apiKey": " pk-site-001 ",
              "productKey": "torque",
              "heartbeatSeconds": 15
            }
            """);

        Assert.True(parsed.Enabled);
        Assert.Equal("http://10.1.17.221:8082", parsed.BaseUrl);
        Assert.Equal("http://10.1.17.221:8082/hubs/devices", parsed.HubUrl);
        Assert.Equal("appframework", parsed.AppKey);
        Assert.Equal("pk-site-001", parsed.ApiKey);
        Assert.Equal("torque", parsed.ProductKey);
        Assert.Equal(15, parsed.HeartbeatSeconds);
    }

    [Theory]
    [InlineData("{\"baseUrl\":\"ftp://host\"}")]
    [InlineData("{\"apiKey\":\"line\\nbreak\"}")]
    [InlineData("{\"heartbeatSeconds\":1}")]
    [InlineData("[]")]
    public void Parse_InvalidInput_Throws(string json)
    {
        Assert.Throws<FormatException>(() => ServerProvisioning.Parse(json));
    }

    [Fact]
    public void Execute_NoProvisioningFile_SkipsWithoutFailure()
    {
        var lines = new List<string>();
        new WriteServerConnectionStep().Execute(CreateContext(lines), CreateStep());
        Assert.False(File.Exists(_target));
        Assert.Contains(lines, line => line.Contains("未提供站点服务器连接配置", StringComparison.Ordinal));
    }

    [Fact]
    public void Execute_MergesExplicitFieldsAndPreservesUserSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
        File.WriteAllText(_target, """
            {
              "Version": 1,
              "Enabled": false,
              "HeartbeatSeconds": 25,
              "UserName": "legacy-device"
            }
            """);

        string source = WriteProvisioning("""
            {
              "baseUrl": "http://10.1.17.221:8082",
              "appKey": "appframework",
              "apiKey": "pk-site-001",
              "productKey": "torque"
            }
            """);

        var lines = new List<string>();
        new WriteServerConnectionStep().Execute(CreateContext(lines), CreateStep(source));

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_target));
        JsonElement root = doc.RootElement;
        Assert.True(root.GetProperty("Enabled").GetBoolean());
        Assert.Equal("http://10.1.17.221:8082", root.GetProperty("BaseUrl").GetString());
        Assert.Equal("appframework", root.GetProperty("AppKey").GetString());
        Assert.Equal("pk-site-001", root.GetProperty("ApiKey").GetString());
        Assert.Equal("torque", root.GetProperty("ProductKey").GetString());
        Assert.Equal(25, root.GetProperty("HeartbeatSeconds").GetInt32());
        Assert.Equal("legacy-device", root.GetProperty("UserName").GetString());

        Assert.DoesNotContain(lines, line => line.Contains("pk-site-001", StringComparison.Ordinal));
    }

    [Fact]
    public void Execute_ExplicitMissingFile_FailsLoudly()
    {
        CommandLineOptions options = CommandLineOptions.Parse(
            [$"/SERVERCONFIG={Path.Combine(_root, "missing.json")}"]);

        var ex = Assert.Throws<InstallStepException>(() =>
            new WriteServerConnectionStep().Execute(CreateContext([], options), CreateStep()));

        Assert.Contains("未找到站点服务器连接配置", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Execute_HalfCredentials_ThrowsAndLeavesTargetUntouched()
    {
        string source = WriteProvisioning("""
            { "appKey": "appframework" }
            """);

        Assert.Throws<InstallStepException>(() =>
            new WriteServerConnectionStep().Execute(CreateContext([]), CreateStep(source)));

        Assert.False(File.Exists(_target));
    }

    [Fact]
    public void Execute_CorruptExistingConfig_RefusesToOverwrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
        File.WriteAllText(_target, "{ not-json");
        string source = WriteProvisioning("""
            { "appKey": "appframework", "apiKey": "pk-site-001" }
            """);

        var ex = Assert.Throws<InstallStepException>(() =>
            new WriteServerConnectionStep().Execute(CreateContext([]), CreateStep(source)));

        Assert.Contains("拒绝覆盖", ex.Message, StringComparison.Ordinal);
        Assert.Equal("{ not-json", File.ReadAllText(_target));
    }

    private string WriteProvisioning(string json)
    {
        string path = Path.Combine(_root, ServerProvisioning.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    private InstallContext CreateContext(
        List<string> lines,
        CommandLineOptions? options = null)
    {
        var logger = new InstallerLogger();
        logger.LineLogged += lines.Add;

        return new InstallContext
        {
            Manifest = new InstallManifest(),
            Logger = logger,
            Options = options ?? CommandLineOptions.Parse([]),
            InstallDirectory = Path.Combine(_root, "app"),
            SourceDirectory = _root,
            WorkDirectory = _root,
            Version = "1.0.0",
            SetupExePath = Path.Combine(_root, "Setup-test.exe"),
            UninstallCopyPath = Path.Combine(_root, "Uninstall", "Uninstall.exe"),
            ProductKey = "torque",
        };
    }

    private StepDef CreateStep(string? source = null) => new()
    {
        Id = "server_connection",
        Type = "WriteServerConnection",
        Component = "app",
        DisplayName = "正在写入站点服务器连接配置…",
        Source = source,
        Target = _target,
    };
}

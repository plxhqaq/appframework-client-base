using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// 首启内置凭据播种与探测的护栏：
/// 授权与安装器已配置的凭据绝不覆盖；全新配置首次启动种入内置 AppKey/ApiKey 并按探测结果决定开关；
/// 结论只落一次（标记），失败后后续启动不再探测，避免离线现场每次开机都吃 15 秒超时。
/// </summary>
public sealed class BuiltInServerProvisioningTests : IDisposable
{
    private const string MarkerSection = "ServerConnection";
    private const string MarkerKey = "BuiltInCredentialsProbed";

    private readonly string _configDir =
        Path.Combine(Path.GetTempPath(), "appfw-server-provision", Guid.NewGuid().ToString("N"));

    private readonly ConfigManager _config;

    public BuiltInServerProvisioningTests()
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
            // 临时目录清理尽力而为
        }
    }

    [Fact]
    public async Task FirstLaunch_ProbeSucceeds_SeedsCredentialsAndKeepsEnabled()
    {
        ServerConnectionSettings? probed = null;

        bool enabled = await BuiltInServerProvisioning.ApplyOnceAsync(
            _config,
            (settings, _) =>
            {
                probed = settings;
                return Task.FromResult(ServerConnectionProbeResult.Ok(DateTimeOffset.UtcNow.AddHours(1)));
            },
            CancellationToken.None);

        ServerConnectionSettings saved = _config.Get<ServerConnectionSettings>();
        Assert.True(enabled);
        Assert.True(saved.Enabled);
        Assert.Equal(BuiltInServerProvisioning.AppKey, saved.AppKey);
        Assert.Equal(BuiltInServerProvisioning.ApiKey, saved.ApiKey);
        Assert.NotNull(probed);
        Assert.Equal(BuiltInServerProvisioning.AppKey, probed!.AppKey);
        Assert.True(IsMarkedCompleted());
    }

    [Fact]
    public async Task FirstLaunch_ProbeFails_DisablesServerConnectionAndMarksCompleted()
    {
        bool enabled = await BuiltInServerProvisioning.ApplyOnceAsync(
            _config,
            (_, _) => Task.FromResult(ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.Network, "offline")),
            CancellationToken.None);

        ServerConnectionSettings saved = _config.Get<ServerConnectionSettings>();
        Assert.False(enabled);
        Assert.False(saved.Enabled);
        Assert.Equal(BuiltInServerProvisioning.AppKey, saved.AppKey);
        Assert.Equal(BuiltInServerProvisioning.ApiKey, saved.ApiKey);
        Assert.True(IsMarkedCompleted());
    }

    [Fact]
    public async Task AlreadyProbed_DoesNotProbeOrOverwriteAgain()
    {
        _config.SetValue(MarkerSection, MarkerKey, true);
        _config.Set(new ServerConnectionSettings
        {
            Enabled = false,
            AppKey = "custom-app",
            ApiKey = "custom-key",
        });

        bool probed = false;
        bool enabled = await BuiltInServerProvisioning.ApplyOnceAsync(
            _config,
            (_, _) =>
            {
                probed = true;
                return Task.FromResult(ServerConnectionProbeResult.Ok(DateTimeOffset.UtcNow));
            },
            CancellationToken.None);

        ServerConnectionSettings saved = _config.Get<ServerConnectionSettings>();
        Assert.False(probed);
        Assert.False(enabled);
        Assert.False(saved.Enabled);
        Assert.Equal("custom-app", saved.AppKey);
        Assert.Equal("custom-key", saved.ApiKey);
    }

    [Fact]
    public async Task ExistingCredentials_ArePreservedAndNotProbed()
    {
        _config.Set(new ServerConnectionSettings
        {
            Enabled = false,
            AppKey = "custom-app",
            ApiKey = "custom-key",
        });

        bool probed = false;
        bool enabled = await BuiltInServerProvisioning.ApplyOnceAsync(
            _config,
            (_, _) =>
            {
                probed = true;
                return Task.FromResult(ServerConnectionProbeResult.Ok(DateTimeOffset.UtcNow));
            },
            CancellationToken.None);

        ServerConnectionSettings saved = _config.Get<ServerConnectionSettings>();
        Assert.False(probed);
        Assert.False(enabled);
        Assert.False(saved.Enabled);
        Assert.Equal("custom-app", saved.AppKey);
        Assert.Equal("custom-key", saved.ApiKey);
        Assert.True(IsMarkedCompleted());
    }

    [Fact]
    public async Task PartialCredentials_AreNotMixedWithBuiltIn()
    {
        _config.Set(new ServerConnectionSettings
        {
            Enabled = true,
            AppKey = "custom-app",
            ApiKey = string.Empty,
        });

        bool probed = false;
        bool enabled = await BuiltInServerProvisioning.ApplyOnceAsync(
            _config,
            (_, _) =>
            {
                probed = true;
                return Task.FromResult(ServerConnectionProbeResult.Ok(DateTimeOffset.UtcNow));
            },
            CancellationToken.None);

        ServerConnectionSettings saved = _config.Get<ServerConnectionSettings>();
        Assert.False(probed);
        Assert.True(enabled);
        Assert.True(saved.Enabled);
        Assert.Equal("custom-app", saved.AppKey);
        Assert.Equal(string.Empty, saved.ApiKey);
        Assert.True(IsMarkedCompleted());
    }

    private bool IsMarkedCompleted() => _config.GetValue(MarkerSection, MarkerKey) is bool applied && applied;
}

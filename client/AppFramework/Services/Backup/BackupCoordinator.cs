using System.IO;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Module;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using AppFramework.Server.Shared.Identity;
using AppFramework.Service.Login.OperationLog;
using AppFramework.Service.Profile.Manager;
using AppFramework.UI.Notifications;

namespace AppFramework.Services.Backup;

/// <summary>备份协调层对外契约（ST-13）：上传打包、列表/手动恢复，以及订阅网关下发事件后的应用编排。</summary>
public interface IBackupCoordinator : IDisposable
{
    /// <summary>启动事件订阅 + 工位状态上报循环（幂等；组合根在服务器网关启动后调用一次）。</summary>
    void Start();

    /// <summary>本机当前是否处于待机（无工位，或全部工位非 Running/Starting）。供 UI 恢复前置提示。</summary>
    bool IsIdleNow { get; }

    /// <summary>打包本地配置（配置根目录下的 *.json）并上传为 Config 类备份。</summary>
    Task<BackupUploadResult> UploadConfigAsync(CancellationToken cancellationToken = default);

    /// <summary>导出选定档案并上传为 Profile 类备份。<paramref name="profileNames"/> 为空表示拒绝（无档案可备份）。</summary>
    Task<BackupUploadResult> UploadProfilesAsync(IReadOnlyList<string> profileNames, CancellationToken cancellationToken = default);

    /// <summary>本机备份历史列表（离线/失败返回空表）。</summary>
    Task<IReadOnlyList<BackupDto>> ListAsync(BackupPayloadKind? kind, CancellationToken cancellationToken = default);

    /// <summary>
    /// 历史列表（跨设备，服务端可见的全部备份），供“历史与恢复”页按本设备 / 同分支同版本其他设备两块分组。
    /// </summary>
    Task<IReadOnlyList<BackupDto>> ListAllVisibleAsync(BackupPayloadKind? kind, CancellationToken cancellationToken = default);

    /// <summary>取当前安装实例身份三元组（InstallationId + FrameworkVersion + Branch），供客户端侧对跨安装实例备份分组。</summary>
    BackupDeviceContext GetSelfContext();

    /// <summary>从服务端手动恢复一份备份到本机（非待机时拒绝；应用前本地预备份，失败回滚）。</summary>
    Task<BackupApplyResult> RestoreFromServerAsync(BackupDto backup, CancellationToken cancellationToken = default);
}

/// <summary>应用/恢复结果（含面向用户的提示语）。</summary>
public sealed record BackupApplyResult(bool Success, string? Message);

/// <summary>
/// 本机设备身份与版本上下文（与 <c>BackupClient.UploadAsync</c> 向服务端上报的三元组同源同口径），
/// 供“历史与恢复”页客户端侧将跨设备备份拆分为本设备 / 同分支同版本其他设备两块。
/// <para>取不到时回退 null/DefaultBranchName，与上传侧一致；确保“自己看自己”时过滤不会错删。</para>
/// </summary>
public sealed record BackupDeviceContext(Guid? InstallationId, string? FrameworkVersion, string? Branch);

/// <summary>
/// <see cref="IBackupCoordinator"/> 实现（ST-13 客户端侧编排）。放 App 层——它同时需要：
/// 配置根目录（<see cref="ConfigManager"/>）、档案读写（<see cref="IProfileManager"/>）、
/// 工位待机判定（<see cref="IStationRuntimeProvider"/>）、REST 上下载（<see cref="BackupClient"/>）、
/// 下发事件/回执（<see cref="IServerGateway"/>）、审计（<see cref="IOperationLogService"/>）与重启（<see cref="App"/>）。
/// <para>
/// 关键约束（任务 §3/§7）：接收下发时<b>本地二次自检待机</b>（不信任服务端镜像单独结果），非待机直接回失败回执；
/// 应用前把当前配置/档案快照到 <c>BackupBeforeApply/</c>；写文件后回 <c>ConfigPushAck</c>；
/// 仅当 <c>RestartAfterApply</c> 且应用成功才 <see cref="App.Restart"/>；应用异常回滚到快照并回失败回执。
/// </para>
/// </summary>
public sealed class BackupCoordinator : IBackupCoordinator
{
    private const string LogSource = "BackupCoordinator";
    private const string IdentityFileName = "ClientIdentity.json";

    /// <summary>工位状态上报轮询周期（秒）——与下发门禁联动足够及时又不刷屏。</summary>
    private const int ReportIntervalSeconds = 3;

    /// <summary>下发重启的居中倒计时秒数（问题 2：用户可在时限内取消自动重启）。</summary>
    private const int RestartPromptSeconds = 5;

    /// <summary>倒计时弹窗去重键：“下发自带重启”与“独立重启指令”两路共用一窗（日志 16:21:02 双 Restart 现场的反制）。</summary>
    private const string RestartPromptKey = "srv-restart";

    private readonly IServerGateway _gateway;
    private readonly BackupClient _backupClient;
    private readonly IProfileManager _profileManager;
    private readonly IStationRuntimeProvider _runtimeProvider;
    private readonly IOperationLogService _operationLog;
    private readonly IConfigManager _config;
    private readonly INotificationService _notification;

    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();

    private int _started;
    private DeviceOnlineStatus? _lastReported;

    public BackupCoordinator(
        IServerGateway gateway,
        BackupClient backupClient,
        IProfileManager profileManager,
        IStationRuntimeProvider runtimeProvider,
        IOperationLogService operationLog,
        IConfigManager config,
        INotificationService notification)
    {
        _gateway = gateway;
        _backupClient = backupClient;
        _profileManager = profileManager;
        _runtimeProvider = runtimeProvider;
        _operationLog = operationLog;
        // G7-4：配置与轻提示改走构造注入（容器发放的 IConfigManager/INotificationService 与 ConfigManager.Instance/AppMessage 静态门面同一实例），行为逐字中性
        _config = config;
        _notification = notification;
    }

    /// <inheritdoc/>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _gateway.PushConfigReceived += HandlePushConfig;
        _gateway.RestartReceived += HandleRestart;
        _ = Task.Run(() => ReportLoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <inheritdoc/>
    public bool IsIdleNow
    {
        get
        {
            try
            {
                IReadOnlyList<IStationRuntime> runtimes = _runtimeProvider.Runtimes;
                // 待机=所有工位状态机处于初始空闲/等待态（模块 IsIdle，如扭力测试 Wait）；
                // 未装配工位（空集/初始化前）All 天然为 true，视为待机
                return runtimes.All(r => r.IsIdle);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"读取工位状态失败（按非待机处理，安全侧拒绝应用）：{ex.Message}", LogSource, category: LogCategory.Device);
                return false;
            }
        }
    }

    private string ConfigDirectory => _config.BaseDirectory;
    // 备份暂存/应用前快照是临时中间产物，统一放 {app}\Temp 下，避免占用每用户配置目录（C 盘）
    private string StagingDirectory => Path.Combine(AppPathPlaceholder.TempRootDirectory, "BackupStaging");
    private string BeforeApplyDirectory => Path.Combine(AppPathPlaceholder.TempRootDirectory, "BackupBeforeApply");

    /// <summary>
    /// 本机当前分支（与上传/注册同源：本地配置为准，读失败回落 default）。
    /// 分支为空按 default 归一，与 <see cref="BranchNames"/> 同口径。
    /// </summary>
    private string CurrentBranch
    {
        get
        {
            try
            {
                return BranchNames.Normalize(_config.Get<AppFramework.Core.Config.Model.Configuration.VersionBranchSettings>().CurrentBranch);
            }
            catch
            {
                return BranchNames.Default;
            }
        }
    }

    /// <summary>
    /// 分支门禁：备份/下发的分支必须与本机当前分支一致（空值按 default，忽略大小写）。
    /// 服务端已按备份分支选择目标连接，客户端侧再拒一次，防止同机多分支配置串扰。
    /// </summary>
    private bool IsBranchMatch(string? backupBranch) => BranchNames.Same(backupBranch, CurrentBranch);

    private string BranchMismatchMessage(string? backupBranch) =>
        $"分支不匹配：备份属于[{BranchNames.Normalize(backupBranch)}]，本机当前分支为[{CurrentBranch}]；为防止不同分支配置串扰，已拒绝应用。";

    /// <inheritdoc/>
    public async Task<BackupUploadResult> UploadConfigAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var manifest = new ConfigBackupManifest();
            foreach (string path in Directory.GetFiles(ConfigDirectory, "*.json"))
            {
                string fileName = Path.GetFileName(path);
                // 设备身份指纹不属于“配置”，且跨机恢复会污染目标机指纹——永不进备份
                if (string.Equals(fileName, IdentityFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                manifest.Files[fileName] = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }

            if (manifest.Files.Count == 0)
            {
                return BackupUploadResult.Fail("未找到任何配置文件可备份。");
            }

            // 备份名带设备显示名（自定义名+机器名）：多台设备共用服务端时，光看机器名难辨认是哪台
            string name = $"config_{Sanitize(_gateway.DeviceName)}_{DateTime.Now:yyyyMMdd-HHmmss}";
            return await _backupClient.UploadAsync(BackupPayloadKind.Config, name, manifest.ToJson(), null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"打包配置备份失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
            return BackupUploadResult.Fail(ex.Message);
        }
    }

    /// <inheritdoc/>
    public async Task<BackupUploadResult> UploadProfilesAsync(IReadOnlyList<string> profileNames, CancellationToken cancellationToken = default)
    {
        if (profileNames is null || profileNames.Count == 0)
        {
            return BackupUploadResult.Fail("未选择任何档案。");
        }

        string temp = Path.Combine(StagingDirectory, $"profiles_export_{Guid.NewGuid():N}.json");
        try
        {
            Directory.CreateDirectory(StagingDirectory);
            _profileManager.ExportProfilesToFile(profileNames, temp);
            string body = await File.ReadAllTextAsync(temp, cancellationToken).ConfigureAwait(false);

            string name = $"profiles_{Sanitize(_gateway.DeviceName)}_{DateTime.Now:yyyyMMdd-HHmmss}";
            return await _backupClient.UploadAsync(BackupPayloadKind.Profile, name, body, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"打包档案备份失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
            return BackupUploadResult.Fail(ex.Message);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BackupDto>> ListAsync(BackupPayloadKind? kind, CancellationToken cancellationToken = default)
        => _backupClient.ListAsync(kind, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<BackupDto>> ListAllVisibleAsync(BackupPayloadKind? kind, CancellationToken cancellationToken = default)
        => _backupClient.ListAllVisibleAsync(kind, cancellationToken);

    /// <inheritdoc/>
    public BackupDeviceContext GetSelfContext()
    {
        string? version = null;
        try { version = AppFramework.Core.AppInfo.AppInfoStore.Current.Version; }
        catch { /* 不阻断，回退 null */ }
        string? branch = null;
        try { branch = _config.Get<AppFramework.Core.Config.Model.Configuration.VersionBranchSettings>().CurrentBranch; }
        catch { branch = AppFramework.Core.Config.Model.Configuration.VersionBranchSettings.DefaultBranchName; }
        return new BackupDeviceContext(_gateway.ServerInstallationId, version, branch);
    }

    /// <inheritdoc/>
    public async Task<BackupApplyResult> RestoreFromServerAsync(BackupDto backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (!IsIdleNow)
        {
            return new BackupApplyResult(false, "设备正在运行测试，处于非待机状态；请停止后重试恢复。");
        }

        // 分支硬门禁：不同分支的配置结构可能不同，拒绝跨分支恢复（同机多分支配置串扰防护）。
        if (!IsBranchMatch(backup.Branch))
        {
            string message = BranchMismatchMessage(backup.Branch);
            AppLogger.Warn("手动恢复被拒：" + message, LogSource, category: LogCategory.External);
            _operationLog.LogAction(OperationAction.ConfigPushApply, backup.Id.ToString("N"),
                $"手动恢复被拒（分支不匹配）：{backup.Name}", success: false, error: message);
            return new BackupApplyResult(false, message);
        }

        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? snapshotDir = null;
        try
        {
            string body = await ResolveBodyAsync(backup.DownloadUrl ?? $"/api/v1/client/backups/{backup.Id:D}/download", null, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(body))
            {
                return new BackupApplyResult(false, "无法获取备份载荷（下载失败或内容为空）。");
            }

            snapshotDir = TakeSnapshot(backup.Kind);
            ApplyBody(backup.Kind, body);

            _operationLog.LogAction(OperationAction.ConfigPushApply, backup.Id.ToString("N"), $"手动恢复：{backup.Name}（{backup.Kind}）");
            return new BackupApplyResult(true, backup.Kind == BackupPayloadKind.Config
                ? "配置已恢复；部分配置需重启后完全生效。"
                : "档案已恢复。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"手动恢复备份失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
            TryRollback(backup.Kind, snapshotDir);
            _operationLog.LogAction(OperationAction.ConfigPushApply, backup.Id.ToString("N"), $"手动恢复：{backup.Name}", success: false, error: ex.Message);
            return new BackupApplyResult(false, ex.Message);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    // ==== 下发接收（服务端经 Hub 推送）====

    /// <summary>配置下发确认弹窗倒计时（秒）。</summary>
    private const int PushConfirmSeconds = 60;

    private void HandlePushConfig(ConfigPushCommand cmd)
    {
        // 分支硬门禁：服务端已按备份分支选连接，客户端再校验一次本机当前分支，防错投/串扰。
        if (!IsBranchMatch(cmd.Branch))
        {
            string message = BranchMismatchMessage(cmd.Branch);
            AppLogger.Warn("下发被拒：" + message, LogSource, category: LogCategory.External);
            _notification.Error(message);
            _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"),
                "下发被拒（分支不匹配）", success: false, error: message);
            _ = Task.Run(() => AckAsync(cmd.BackupId, false, message), CancellationToken.None);
            return;
        }

        // 发出确认弹窗：用户主动确认才应用，超时自动取消（防止配置被误改）
        string kindDisplay = cmd.Kind == BackupPayloadKind.Config ? "配置" : "档案";
        string backupName = cmd.BackupId.ToString("N")[..8]; // 取 BackupId 前 8 位作展示
        string key = $"PUSH|{cmd.BackupId:N}";

        NotificationManager.ConfigPushConfirm(
            key,
            kindDisplay,
            backupName,
            _gateway.DeviceName,
            PushConfirmSeconds,
            onConfirmed: () =>
            {
                AppLogger.Info($"用户确认应用下发（{kindDisplay} BackupId={cmd.BackupId:N}）", LogSource, category: LogCategory.External);
                _ = Task.Run(() => ApplyPushAsync(cmd), CancellationToken.None);
            },
            onCancelled: () =>
            {
                AppLogger.Info($"用户取消/超时拒绝下发（{kindDisplay} BackupId={cmd.BackupId:N}）", LogSource, category: LogCategory.External);
                _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"), $"下发被拒：用户取消/超时");
                _ = Task.Run(() => AckAsync(cmd.BackupId, false, "用户取消或超时未确认，未应用下发。"), CancellationToken.None);
            });
    }

    private void HandleRestart(RestartCommand reason)
    {
        AppLogger.Info($"收到服务端重启指令：{reason?.Reason ?? "(无原因)"}", LogSource, category: LogCategory.External);
        _operationLog.LogAction(OperationAction.ConfigPushApply, "restart", "服务端指令重启");
        // 不再立即 App.Restart()：与下发自带重启同路归一进 5s 倒计时弹窗（可取消）；
        // 旧实现两路各调一次 Restart → 双 cmd 拉起双实例，二重实例在拆除期弹提示窗即“全黑错误窗”（问题 3）
        RequestRestartPrompt(reason?.Reason);
    }

    /// <summary>
    /// 重启请求统一出口（问题 2/3）：居中倒计时弹窗，超时/点「立即重启」才 App.Restart，
    /// 「取消自动重启」仅关窗（已应用的配置/档案不受影响）；同键去重保证双入口也只一窗一次重启。
    /// </summary>
    private void RequestRestartPrompt(string? reason)
    {
        string detail = string.IsNullOrWhiteSpace(reason)
            ? "服务端请求重启客户端。"
            : $"服务端请求重启：{reason}";
        NotificationManager.RestartCountdown(
            RestartPromptKey, null,
            $"{detail}将在 {RestartPromptSeconds} 秒后自动重启；可取消自动重启或立即重启。",
            RestartPromptSeconds, App.Restart);
    }

    private async Task ApplyPushAsync(ConfigPushCommand cmd)
    {
        // 分支硬门禁：确认弹窗期间（或旧服务端未带分支时）复查本机分支，不匹配只回失败回执、不动本地文件。
        if (!IsBranchMatch(cmd.Branch))
        {
            string message = BranchMismatchMessage(cmd.Branch);
            AppLogger.Warn("下发应用被拒：" + message, LogSource, category: LogCategory.External);
            _notification.Error(message);
            await AckAsync(cmd.BackupId, false, message).ConfigureAwait(false);
            _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"),
                "下发应用被拒（分支不匹配）", success: false, error: message);
            return;
        }

        // §7 双保险：本地二次自检待机，非待机直接回失败原因（不信任服务端镜像单独结果）
        if (!IsIdleNow)
        {
            _notification.Warning("设备正在运行测试（非待机），已拒绝应用服务端下发。");
            await _gateway.ReportConfigPushAckAsync(new ConfigPushAck(cmd.BackupId, false, "设备处于运行状态，本地拒绝应用。")).ConfigureAwait(false);
            _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"), "下发被拒：非待机", success: false, error: "设备运行中");
            return;
        }

        await _applyGate.WaitAsync().ConfigureAwait(false);
        string? snapshotDir = null;
        try
        {
            string? body = await ResolveBodyForCommandAsync(cmd, CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrEmpty(body))
            {
                _notification.Error("下发应用失败：载荷缺失或下载失败。");
                await AckAsync(cmd.BackupId, false, "载荷缺失或下载失败（无内联内容且下载地址不可用）.").ConfigureAwait(false);
                _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"), "下发应用失败：载荷缺失", success: false, error: "无载荷");
                return;
            }

            // 覆盖在用配置/档案前必先本地快照（回滚依据）
            snapshotDir = TakeSnapshot(cmd.Kind);
            ApplyBody(cmd.Kind, body);

            await AckAsync(cmd.BackupId, true, null).ConfigureAwait(false);
            _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"), $"下发应用成功：{cmd.Kind}，RestartAfterApply={cmd.RestartAfterApply}");
            _notification.Success(cmd.Kind == BackupPayloadKind.Config ? "服务端下发的配置已应用。" : "服务端下发的档案已应用。");

            if (cmd.RestartAfterApply)
            {
                AppLogger.Info("下发应用成功且要求重启，进入倒计时确认。", LogSource, category: LogCategory.External);
                RequestRestartPrompt("配置已应用，按要求重启");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"下发应用失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
            _notification.Error($"下发应用失败，已回滚：{ex.Message}");
            TryRollback(cmd.Kind, snapshotDir);
            await AckAsync(cmd.BackupId, false, $"应用失败，已回滚：{ex.Message}").ConfigureAwait(false);
            _operationLog.LogAction(OperationAction.ConfigPushApply, cmd.BackupId.ToString("N"), "下发应用失败", success: false, error: ex.Message);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task AckAsync(Guid backupId, bool success, string? message)
    {
        try
        {
            await _gateway.ReportConfigPushAckAsync(new ConfigPushAck(backupId, success, message)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 回执失败只记日志：服务端按超时标记失败，不影响本地已应用/已回滚的事实
            AppLogger.Warn($"下发回执发送异常：{ex.Message}", LogSource, category: LogCategory.External);
        }
    }

    private async Task<string?> ResolveBodyForCommandAsync(ConfigPushCommand cmd, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(cmd.PayloadJson))
        {
            return cmd.PayloadJson;
        }

        if (string.IsNullOrEmpty(cmd.DownloadUrl))
        {
            return null;
        }

        // 大载荷：REST 拉取到临时文件（按指令携带的 sha256 校验）后读文本
        return await ResolveBodyAsync(cmd.DownloadUrl, cmd.Sha256, ct).ConfigureAwait(false);
    }

    private async Task<string?> ResolveBodyAsync(string downloadUrl, string? expectedSha, CancellationToken ct)
    {
        Directory.CreateDirectory(StagingDirectory);
        string dest = Path.Combine(StagingDirectory, $"fetch_{Guid.NewGuid():N}.payload");
        try
        {
            BackupDownloadResult r = await _backupClient.DownloadAsync(downloadUrl, StagingDirectory, expectedSha, null, ct).ConfigureAwait(false);
            if (!r.Verified || r.FilePath is null)
            {
                AppLogger.Warn($"备份下载未通过校验或缺文件：{r.ErrorMessage}", LogSource, category: LogCategory.External);
                return null;
            }

            return await File.ReadAllTextAsync(r.FilePath, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(dest);
        }
    }

    // ==== 应用 / 快照 / 回滚 ====

    private void ApplyBody(BackupPayloadKind kind, string body)
    {
        if (kind == BackupPayloadKind.Config)
        {
            ConfigBackupManifest? manifest = ConfigBackupManifest.FromJson(body);
            if (manifest is null || manifest.Files.Count == 0)
            {
                throw new InvalidDataException("配置备份载荷无效（清单为空或解析失败）。");
            }

            Directory.CreateDirectory(ConfigDirectory);
            foreach ((string name, string content) in manifest.Files)
            {
                // 只接受纯文件名（含 .json），杜绝路径穿越改写别处
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Warn($"跳过非法配置文件名：{name}", LogSource, category: LogCategory.Data);
                    continue;
                }

                if (string.Equals(name, IdentityFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.WriteAllText(Path.Combine(ConfigDirectory, name), content);
            }
            // ConfigManager 的文件监视器会在外部写入后使缓存失效并同步，无需手动重载
        }
        else
        {
            string temp = Path.Combine(StagingDirectory, $"apply_profiles_{Guid.NewGuid():N}.json");
            Directory.CreateDirectory(StagingDirectory);
            File.WriteAllText(temp, body);
            try
            {
                var profiles = _profileManager.ReadProfilesFromFile(temp);
                foreach (var profile in profiles)
                {
                    _profileManager.SaveProfile(profile);
                }

                AppLogger.Info($"档案下发/恢复应用完成：{profiles.Count} 个。", LogSource, category: LogCategory.External);
            }
            finally
            {
                TryDelete(temp);
            }
        }
    }

    /// <summary>应用前把当前配置目录（和/或档案目录）快照到 <c>BackupBeforeApply/{时间戳}/</c>，返回快照目录。</summary>
    private string TakeSnapshot(BackupPayloadKind kind)
    {
        string dir = Path.Combine(BeforeApplyDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        try
        {
            Directory.CreateDirectory(dir);
            if (kind is BackupPayloadKind.Config or BackupPayloadKind.Profile)
            {
                CopyDir(Path.Combine(dir, "config"), ConfigDirectory, "*.json");
            }

            if (kind == BackupPayloadKind.Profile)
            {
                CopyDir(Path.Combine(dir, "profiles"), _profileManager.ProfilesDirectory, "*.json");
            }
        }
        catch (Exception ex)
        {
            // 快照失败不阻断应用（可能磁盘只读）：但会削弱回滚能力，记警
            AppLogger.Warn($"应用前本地快照失败（回滚将不可用）：{ex.Message}", LogSource, category: LogCategory.Data);
        }

        return dir;
    }

    private void TryRollback(BackupPayloadKind kind, string? snapshotDir)
    {
        if (snapshotDir is null || !Directory.Exists(snapshotDir))
        {
            AppLogger.Warn("无可用快照，跳过回滚。", LogSource, category: LogCategory.Data);
            return;
        }

        try
        {
            string cfgSnap = Path.Combine(snapshotDir, "config");
            if (Directory.Exists(cfgSnap))
            {
                CopyDir(ConfigDirectory, cfgSnap, "*.json", overwrite: true);
            }

            if (kind == BackupPayloadKind.Profile)
            {
                string profSnap = Path.Combine(snapshotDir, "profiles");
                if (Directory.Exists(profSnap))
                {
                    CopyDir(_profileManager.ProfilesDirectory, profSnap, "*.json", overwrite: true);
                }
            }

            AppLogger.Info($"已从快照回滚：{snapshotDir}", LogSource, category: LogCategory.Data);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"回滚失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
        }
    }

    // ==== 工位状态上报 ====

    private async Task ReportLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(ReportIntervalSeconds), ct).ConfigureAwait(false);

                if (!_gateway.IsOnline)
                {
                    // 断线后清空上次值，重连即重新上报一次（幂等，服务端镜像据此刷新门禁）
                    _lastReported = null;
                    continue;
                }

                DeviceOnlineStatus target = IsIdleNow ? DeviceOnlineStatus.Idle : DeviceOnlineStatus.Online;
                // 先喂给网关：心跳会携带同一状态，服务端门禁不再被“心跳恒 Online”覆盖回运行态。
                _gateway.StationStatus = target;
                if (_lastReported == target)
                {
                    continue;
                }

                // 再即时上报一次，避免等下一个心跳周期才刷新门禁（心跳随后会持续保持该值）。
                await _gateway.ReportStationStateAsync(target, ct).ConfigureAwait(false);
                _lastReported = target;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            AppLogger.Error($"工位状态上报循环异常退出：{ex.Message}", ex, LogSource, category: LogCategory.External);
        }
    }

    private static void CopyDir(string destDir, string srcDir, string pattern, bool overwrite = false)
    {
        if (!Directory.Exists(srcDir))
        {
            return;
        }

        Directory.CreateDirectory(destDir);
        foreach (string src in Directory.GetFiles(srcDir, pattern))
        {
            File.Copy(src, Path.Combine(destDir, Path.GetFileName(src)), overwrite);
        }
    }

    private static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            s = s.Replace(c, '_');
        }
        return s;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败无害
        }
    }

    public void Dispose()
    {
        if (_started == 0)
        {
            return;
        }

        _gateway.PushConfigReceived -= HandlePushConfig;
        _gateway.RestartReceived -= HandleRestart;
        _stop.Cancel();
        _applyGate.Dispose();
        _stop.Dispose();
    }
}

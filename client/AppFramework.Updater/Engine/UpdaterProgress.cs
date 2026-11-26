namespace AppFramework.Updater.Engine;

/// <summary>
/// 更新器进度快照（供无边框提示窗渲染）：<paramref name="Percent"/> 为 0~100 的整体进度，
/// <paramref name="Message"/> 为当前阶段文案。引擎与 UI 解耦——引擎只 <c>Report</c>，不感知呈现方式。
/// </summary>
internal readonly record struct UpdaterProgress(int Percent, string Message);

/// <summary>
/// 编排结果（供提示窗定格）：<paramref name="ExitCode"/> 为退出码（见 <see cref="UpdaterConstants"/>），
/// <paramref name="LogPath"/> 为本次日志绝对路径（失败时直接亮给操作者，省去“找不到日志在哪”），
/// <paramref name="FailureMessage"/> 为失败原因原文（成功时为 null）。
/// </summary>
internal readonly record struct UpdaterRunResult(int ExitCode, string LogPath, string? FailureMessage);

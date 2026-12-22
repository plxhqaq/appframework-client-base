using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using AppFramework.Communication.Server;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Rendering;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Service.Documents;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 文档页（ST-14）：本地副本 + 服务端清单两份列表（单列卡片流，版式同备份页/数据管理页）。
    /// <para>
    /// 数据面全部走 <see cref="DocumentSyncService"/>（本地副本/增量同步/在线查看），
    /// 服务端相关动作受 <see cref="ServerFeatureGate"/> 的 <see cref="ServerFeature.OnlineDocs"/> 门禁：
    /// 离线时“同步/刷新清单/在线查看”一律禁用，本地副本与内置文档照常可读（ST-14 §5 行为规格）。
    /// </para>
    /// <para>
    /// 阅读面已独立成非模态窗（<see cref="DocumentReaderLauncher"/> + <see cref="DocumentReaderViewModel"/>）：
    /// 本 VM 只负责把文档取到（下载/读盘/渲染）并写进阅读窗的 VM，不再自持正文与阅读状态。
    /// 阅读口径不变：Markdown 与纯文本族用 <see cref="MarkdownFlowRenderer"/> 内嵌渲染（含图片），
    /// PDF/HTML 等富格式交系统默认程序打开——客户端不内置 Office/浏览器渲染，也不为这一页新增依赖。
    /// </para>
    /// </summary>
    public class DocumentsViewModel : ViewModelBase
    {
        private const string LogSource = "Documents";

        private readonly DocumentSyncService _sync;
        private readonly IServerGateway _gateway;
        private readonly ServerFeatureGate _featureGate;
        private readonly INotificationService _notification;

        // 离线门禁回写（ST-11 口径）：BCL IObservable<bool> + 内部 IObserver，不引 System.Reactive 的订阅扩展
        private bool _isDocsFeatureOn;

        public DocumentsViewModel(DocumentSyncService sync, IServerGateway gateway, ServerFeatureGate featureGate, INotificationService notification)
        {
            _sync = sync;
            _gateway = gateway;
            _featureGate = featureGate;
            _notification = notification;

            featureGate.IsFeatureEnabled(ServerFeature.OnlineDocs)
                .Subscribe(new ObserverAdapter<bool>(on => { _isDocsFeatureOn = on; RaiseGateChanged(); }));
            gateway.ObserveState()
                .Subscribe(new ObserverAdapter<ServerConnectionState>(state => ServerStateText = ServerStateTextOf(state)));

            SyncCommand = ReactiveCommand.CreateFromTask(SyncAsync, this.WhenAnyValue(x => x.CanSync));
            LoadManifestCommand = ReactiveCommand.CreateFromTask(LoadManifestAsync, this.WhenAnyValue(x => x.CanSync));
            OpenLocalCommand = ReactiveCommand.CreateFromTask<LocalDocItem, RxVoid>(OpenLocalAsync);
            OpenServerCommand = ReactiveCommand.CreateFromTask<ServerDocItem, RxVoid>(OpenServerAsync);
            OpenFolderCommand = ReactiveCommand.Create(OpenLocalFolder);
        }

        /// <summary>依赖服务端的能力是否可用（同步/刷新清单/在线查看共用）。</summary>
        public bool CanSync => _isDocsFeatureOn;

        private void RaiseGateChanged()
        {
            this.RaisePropertyChanged(nameof(CanSync));
            // 服务端条目要“在线查看”，门禁收回后一律不可点
            foreach (ServerDocItem item in ServerDocs)
            {
                item.SetCanView(_isDocsFeatureOn);
            }
        }

        #region 列表与状态

        /// <summary>本地副本（配置目录 ClientDocs/ 下、磁盘仍在的条目；含旧版遗留的内置种子条目）。</summary>
        public ObservableCollection<LocalDocItem> LocalDocs { get; } = [];

        /// <summary>服务端发布的客户端文档（仅在线且刷新成功后有内容）。</summary>
        public ObservableCollection<ServerDocItem> ServerDocs { get; } = [];

        private int _selectedTab;
        /// <summary>当前页签（0=本地文档，1=服务端文档）。</summary>
        public int SelectedTab
        {
            get => _selectedTab;
            set => this.RaiseAndSetIfChanged(ref _selectedTab, value);
        }

        private string _statusText = string.Empty;
        /// <summary>工具条提示（同步结果/失败原因/离线说明）。</summary>
        public string StatusText
        {
            get => _statusText;
            private set => this.RaiseAndSetIfChanged(ref _statusText, value);
        }

        private string _serverStateText = string.Empty;
        /// <summary>服务器连接状态文案（与版本页同口径，说明门禁为何开着/关着）。</summary>
        public string ServerStateText
        {
            get => _serverStateText;
            private set => this.RaiseAndSetIfChanged(ref _serverStateText, value);
        }

        private SaveButtonState _syncState = SaveButtonState.Default;
        /// <summary>“同步到本地”按钮状态（SaveButtonControl：进行中转圈/成功对勾/失败叉号）。</summary>
        public SaveButtonState SyncState
        {
            get => _syncState;
            set => this.RaiseAndSetIfChanged(ref _syncState, value);
        }

        private SaveButtonState _manifestState = SaveButtonState.Default;
        /// <summary>“刷新清单”按钮状态（同上口径）。</summary>
        public SaveButtonState ManifestState
        {
            get => _manifestState;
            set => this.RaiseAndSetIfChanged(ref _manifestState, value);
        }

        #endregion

        #region 阅读面（交给独立的阅读窗 VM）

        /// <summary>
        /// 取当前挂着的阅读窗视图模型：已开窗时只取回、不开新窗也不起闪；未开窗返回 null。
        /// 页签/列表是本 VM 的事，正文/标题/副提示/取数忙闲都是阅读窗的事，故状态放在阅读窗 VM 上。
        /// </summary>
        private static DocumentReaderViewModel? CurrentReader => DocumentReaderLauncher.CurrentViewModel;

        #endregion

        #region 命令

        public ReactiveCommand<RxVoid, RxVoid> SyncCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LoadManifestCommand { get; }
        public ReactiveCommand<LocalDocItem, RxVoid> OpenLocalCommand { get; }
        public ReactiveCommand<ServerDocItem, RxVoid> OpenServerCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> OpenFolderCommand { get; }

        #endregion

        /// <summary>
        /// 每次进入页面刷新本地副本列表（同步/手工清理目录后回到真相）；
        /// 在线且服务端清单还没取过时顺手取一次，省掉一次点击。
        /// </summary>
        public void Refresh()
        {
            ReloadLocal();
            if (_isDocsFeatureOn && ServerDocs.Count == 0)
            {
                _ = SafeLoadManifestAsync();
            }
        }

        private void ReloadLocal()
        {
            IReadOnlyList<LocalDocEntry> entries = _sync.GetLocalDocs();
            LocalDocs.Clear();
            foreach (LocalDocEntry entry in entries)
            {
                LocalDocs.Add(new LocalDocItem(entry));
            }

            HashSet<string> localHashes = [.. entries.Select(e => e.ContentHash)];
            foreach (ServerDocItem item in ServerDocs)
            {
                item.IsSynced = localHashes.Contains(item.Dto.ContentHash);
            }
        }

        private async Task<RxVoid> SyncAsync()
        {
            SyncState = SaveButtonState.Saving;
            StatusText = T("DO_Syncing", "正在按内容哈希增量同步…");
            try
            {
                DocSyncOutcome outcome = await _sync.SyncAsync().ConfigureAwait(true);
                if (!outcome.Success)
                {
                    StatusText = string.Format(T("DO_SyncFailed", "同步失败：{0}"), outcome.ErrorMessage);
                    SyncState = SaveButtonState.Failed;
                    return RxVoid.Default;
                }

                ReloadLocal();
                SyncState = SaveButtonState.Success;
                StatusText = outcome.Summary.IsNoChange
                    ? T("DO_SyncUpToDate", "本地副本已是最新")
                    : string.Format(
                        T("DO_SyncDone", "同步完成：新增/更新 {0}，未变化 {1}，清理 {2}"),
                        outcome.Summary.Downloaded, outcome.Summary.Skipped, outcome.Summary.Removed);
                if (outcome.Summary.Failed > 0)
                {
                    StatusText = string.Format(
                        T("DO_SyncPartial", "同步完成 {0} 项，失败 {1} 项：{2}"),
                        outcome.Summary.Downloaded, outcome.Summary.Failed, outcome.Summary.FirstError);
                }
            }
            catch (OperationCanceledException)
            {
                StatusText = T("DO_SyncCancelled", "同步已取消");
                SyncState = SaveButtonState.Failed;
            }
            finally
            {
                // 漏网异常兜底：仍是 Saving 就补置 Failed，按钮不永久转圈
                if (SyncState == SaveButtonState.Saving)
                {
                    SyncState = SaveButtonState.Failed;
                }
            }

            return RxVoid.Default;
        }

        private async Task SafeLoadManifestAsync()
        {
            try
            {
                await LoadManifestAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"进入文档页自动取清单失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
            }
        }

        private async Task<RxVoid> LoadManifestAsync()
        {
            ManifestState = SaveButtonState.Saving;
            StatusText = T("DO_ManifestLoading", "正在获取服务端文档清单…");
            try
            {
                DocumentManifestResult manifest = await _sync.GetManifestAsync().ConfigureAwait(true);
                if (!manifest.Success)
                {
                    StatusText = string.Format(T("DO_ManifestFailed", "获取清单失败：{0}"), manifest.ErrorMessage);
                    ManifestState = SaveButtonState.Failed;
                    return RxVoid.Default;
                }

                HashSet<string> localHashes = [.. LocalDocs.Select(i => i.Entry.ContentHash)];
                ServerDocs.Clear();
                foreach (DocumentManifestDto dto in manifest.Items)
                {
                    ServerDocs.Add(new ServerDocItem(dto, localHashes.Contains(dto.ContentHash), CanSync));
                }

                ManifestState = SaveButtonState.Success;
                StatusText = ServerDocs.Count == 0
                    ? T("DO_NoServerDocs", "服务端尚未发布客户端文档")
                    : string.Format(T("DO_ManifestLoaded", "已获取 {0} 篇服务端文档"), ServerDocs.Count);
            }
            catch (OperationCanceledException)
            {
                StatusText = T("DO_ManifestCancelled", "获取已取消");
                ManifestState = SaveButtonState.Failed;
            }
            finally
            {
                if (ManifestState == SaveButtonState.Saving)
                {
                    ManifestState = SaveButtonState.Failed;
                }
            }

            return RxVoid.Default;
        }

        private async Task<RxVoid> OpenLocalAsync(LocalDocItem? item)
        {
            if (item is null)
            {
                return RxVoid.Default;
            }

            string? path = _sync.ResolveLocalPath(item.Entry);
            if (path is null)
            {
                _notification.Warning(T("DO_LocalGone", "本地副本已不在磁盘上，请重新同步"));
                ReloadLocal();
                return RxVoid.Default;
            }

            await ShowFileAsync(path, item.Title, T("DO_SourceLocal", "本地副本"));
            return RxVoid.Default;
        }

        private async Task<RxVoid> OpenServerAsync(ServerDocItem? item)
        {
            if (item is null)
            {
                return RxVoid.Default;
            }

            if (!_isDocsFeatureOn)
            {
                _notification.Warning(T("DO_OfflineHint", "服务器未连接，该功能暂不可用"));
                return RxVoid.Default;
            }

            // 阅读窗已开着时，先把“正在获取…”写到窗里，取完再换正文；未开时不为了一个提示而闪一个空窗
            DocumentReaderViewModel? pending = CurrentReader;
            if (pending is not null)
            {
                pending.IsBusy = true;
                pending.Title = item.Title;
                pending.Hint = T("DO_Downloading", "正在流式获取文档…");
            }

            try
            {
                OnlinePreview preview = await _sync.ViewOnlineAsync(item.Dto).ConfigureAwait(true);
                if (!preview.Success || preview.FilePath is null)
                {
                    if (pending is not null)
                    {
                        pending.Hint = string.Format(T("DO_OpenFailed", "打开失败：{0}"), preview.ErrorMessage);
                    }

                    _notification.Error(string.Format(T("DO_OpenFailed", "打开失败：{0}"), preview.ErrorMessage));
                    return RxVoid.Default;
                }

                await ShowFileAsync(preview.FilePath, item.Title, T("DO_SourceOnline", "在线查看"));
            }
            finally
            {
                if (CurrentReader is { } reader && ReferenceEquals(reader, pending))
                {
                    // 取数结束统一清忙闲：ShowFileAsync 已在同一个 VM 上重新置位时这里不会误盖（只盖未重新置位的分支）
                    if (reader.IsBusy && pending!.IsBusy && reader.Hint == pending.Hint)
                    {
                        reader.IsBusy = false;
                    }
                }
            }

            return RxVoid.Default;
        }

        /// <summary>
        /// 打开一份已在本地的文档到阅读窗（开窗与内容写入都在这里）：Markdown/文本族读出来内嵌渲染
        /// （图片按文档所在目录解析相对路径、远程图交 <see cref="DocumentSyncService.FetchImageAsync"/>），
        /// 其余富格式直接交系统默认程序。
        /// </summary>
        private async Task ShowFileAsync(string path, string title, string sourceLabel)
        {
            DocumentReaderViewModel? reader = DocumentReaderLauncher.ShowOrActivate();
            if (reader is null)
            {
                _notification.Warning(T("DO_ReaderUnavailable", "文档阅读窗口不可用，请重试"));
                return;
            }

            string fileName = Path.GetFileName(path);
            reader.Title = title;

            if (!DocumentSyncService.IsInlineViewable(fileName))
            {
                reader.Document = null;
                reader.CurrentFilePath = path;
                reader.Hint = string.Format(
                    T("DO_RichFormatHint", "该格式（{0}）不在应用内渲染，已改用系统默认程序打开"),
                    Path.GetExtension(fileName));
                DocumentOpener.OpenExternal(path, _notification);
                return;
            }

            reader.IsBusy = true;
            try
            {
                long size = new FileInfo(path).Length;
                string text = await File.ReadAllTextAsync(path, System.Text.Encoding.UTF8).ConfigureAwait(true);

                var context = new MarkdownFlowRenderer.MarkdownRenderContext(
                    Path.GetDirectoryName(path), _sync.FetchImageAsync);
                reader.Document = MarkdownFlowRenderer.Render(text, DocumentSyncService.IsMarkdownSource(fileName), context);
                reader.CurrentFilePath = path;
                reader.Hint = string.Format(
                    T("DO_DocMeta", "{0} · {1} · sha256 {2} · 更新于 {3}"),
                    sourceLabel, DocumentOpener.FormatSize(size), DocumentOpener.ShortHashOf(path), DocumentOpener.LastWriteText(path));
            }
            catch (Exception ex)
            {
                reader.Document = null;
                reader.Hint = string.Format(T("DO_ReadFailed", "读取文档失败：{0}"), ex.Message);
                AppLogger.Error($"读取文档失败（{fileName}）：{ex.Message}", ex, LogSource, category: LogCategory.External);
            }
            finally
            {
                reader.IsBusy = false;
            }
        }

        private void OpenLocalFolder()
        {
            try
            {
                Directory.CreateDirectory(_sync.LocalDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_sync.LocalDirectory}\"") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"打开本地文档目录失败：{ex.Message}", ex, LogSource, category: LogCategory.UserAction);
                _notification.Warning(string.Format(T("DO_OpenFolderFailed", "无法打开目录：{0}"), ex.Message));
            }
        }

        /// <summary>连接状态 → 状态行文案（与状态栏/版本页同一组 i18n 键，不另开词）。</summary>
        private string ServerStateTextOf(ServerConnectionState state) => state switch
        {
            ServerConnectionState.Online => T("SIP_ServerOnline", "已连接"),
            ServerConnectionState.Connecting => T("SIP_ServerConnecting", "连接中"),
            ServerConnectionState.Disabled => T("SIP_ServerDisabled", "未启用"),
            _ => T("SIP_ServerOffline", "未连接"),
        };

        /// <summary>取本地化文案；键缺失时回退调用点自带的中文，保证页面不出现空白。</summary>
        private static string T(string key, string fallback)
        {
            string text = LanguageManager.Instance[key];
            return string.IsNullOrEmpty(text) ? fallback : text;
        }

        /// <summary>
        /// BCL 观察器薄适配：把 <see cref="IObservable{T}"/> 接到委托上，回调统一回 UI 线程执行。
        /// 不用 System.Reactive 的 Subscribe(Action) 扩展：本工程编译图里它会与 ReactiveUI 的订阅扩展产生歧义。
        /// </summary>
        private sealed class ObserverAdapter<T> : IObserver<T>
        {
            private readonly Action<T> _onNext;

            public ObserverAdapter(Action<T> onNext) => _onNext = onNext;

            public void OnNext(T value) => ExecuteOnUIThread(() => _onNext(value));

            public void OnError(Exception error) => AppLogger.Error($"文档页观察器异常：{error.Message}", error, LogSource, category: LogCategory.External);

            public void OnCompleted()
            {
                // 网关退出时完流，无需处理
            }
        }
    }

    /// <summary>
    /// 本地副本行：包 <see cref="LocalDocEntry"/>，把“多大、多久没动、能不能内嵌看”翻译成展示文本。
    /// </summary>
    public class LocalDocItem : ViewModelBase
    {
        public LocalDocItem(LocalDocEntry entry)
        {
            Entry = entry;
        }

        public LocalDocEntry Entry { get; }

        public string Title => Entry.Title;

        /// <summary>内置种子标记（兼容旧版遗留种子；当前默认不再内置文档，通常不显示）。</summary>
        public bool IsBuiltIn => Entry.IsBuiltInSeed;

        /// <summary>能否内嵌渲染（否则行内按钮文案换成“用系统程序打开”）。</summary>
        public bool IsInlineViewable => Entry.IsInlineViewable;

        /// <summary>摘要行：大小 · hash 前 8 位 · 更新时间 · 适用版本。</summary>
        public string Summary
        {
            get
            {
                string version = string.IsNullOrWhiteSpace(Entry.ApplicableVersion)
                    ? string.Empty
                    : $" · {Entry.ApplicableVersion}";
                return $"{FormatSize(Entry.SizeBytes)} · {Entry.ShortHash} · {Entry.UpdatedAt.LocalDateTime:yyyy-MM-dd HH:mm}{version}";
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            int index = 0;
            double value = bytes;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return string.Format(index == 0 ? "{0:0} {1}" : "{0:0.##} {1}", value, units[index]);
        }
    }

    /// <summary>
    /// 服务端清单行：包 <see cref="DocumentManifestDto"/>，附带“本地是否已有同内容”与门禁可用性。
    /// </summary>
    public class ServerDocItem : ViewModelBase
    {
        private bool _isSynced;

        public ServerDocItem(DocumentManifestDto dto, bool isSynced, bool canView)
        {
            Dto = dto;
            _isSynced = isSynced;
            CanView = canView;
        }

        public DocumentManifestDto Dto { get; }

        public string Title => Dto.Title;

        /// <summary>本地副本已是这个 hash（列表给“已同步”徽章，省得用户重复同步）。</summary>
        public bool IsSynced
        {
            get => _isSynced;
            set => this.RaiseAndSetIfChanged(ref _isSynced, value);
        }

        private bool _canView;

        /// <summary>在线查看是否可用（离线门禁，随 <see cref="ServerFeatureGate"/> 翻转）。</summary>
        public bool CanView
        {
            get => _canView;
            private set => this.RaiseAndSetIfChanged(ref _canView, value);
        }

        /// <summary>门禁翻转时由页面 VM 调用（行内“在线查看”按钮随之禁用/恢复）。</summary>
        public void SetCanView(bool value) => CanView = value;

        /// <summary>摘要行：大小 · hash 前 8 位 · 更新时间 · 适用版本。</summary>
        public string Summary
        {
            get
            {
                string version = string.IsNullOrWhiteSpace(Dto.ApplicableVersion)
                    ? string.Empty
                    : $" · {Dto.ApplicableVersion}";
                return $"{FormatSize(Dto.SizeBytes)} · {ShortHash} · {Dto.UpdatedAt.LocalDateTime:yyyy-MM-dd HH:mm}{version}";
            }
        }

        private string ShortHash => Dto.ContentHash.Length >= 8 ? Dto.ContentHash[..8] : Dto.ContentHash;

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            int index = 0;
            double value = bytes;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return string.Format(index == 0 ? "{0:0} {1}" : "{0:0.##} {1}", value, units[index]);
        }
    }
}

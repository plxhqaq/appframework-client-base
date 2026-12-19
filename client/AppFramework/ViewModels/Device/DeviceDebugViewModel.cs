// ============================================================================
//  文件：DeviceDebugViewModel.cs
//  说明：宿主统一「设备调试」页 ViewModel（DI 单例）。侧栏只有一个设备调试入口，
//        进入后同屏以卡片网格展示全部工位；每张工位卡片的 UI/VM 由该工位所属测试
//        模块贡献（经 ITestModuleDescriptor.CreateDeviceDebugPanel），宿主只负责：
//        - 枚举工位运行时（按站号升序，1# 左上角）并聚合模块贡献的卡片；
//        - 驱动 200ms 限流实时刷新与语言切换文本刷新；
//        - 页面级操作权限门控（CanDebugOperate）。
//        宿主不解释卡片内部，仅经 IDeviceDebugStationPanel 多态驱动。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Module;
using ReactiveUI;

namespace AppFramework.ViewModels.Device
{
    /// <summary>
    /// 宿主统一设备调试页 ViewModel。工位卡片集合在构造与
    /// <see cref="IStationRuntimeProvider.RuntimesInitialized"/> 时构建；
    /// 实时刷新由 View 的 Loaded/Unloaded 驱动（DispatcherTimer 200ms + 重入保护）。
    /// </summary>
    public class DeviceDebugViewModel : ViewModelBase
    {
        /// <summary>实时刷新间隔(ms)：限制 UI 刷新频率，减轻界面压力</summary>
        private const int RealtimeRefreshIntervalMs = 200;

        private readonly IStationRuntimeProvider _provider;
        private readonly ITestModuleRegistry _registry;
        private DispatcherTimer? _refreshTimer;
        private bool _refreshing;
        private int _stationColumns = 1;

        private readonly ObservableAsPropertyHelper<bool> _canDebugOperate;
        /// <summary>设备调试操作权限（响应式，随登录状态自动更新；卡片内操作区据此门控）</summary>
        public bool CanDebugOperate => _canDebugOperate.Value;

        public DeviceDebugViewModel(
            IStationRuntimeProvider provider,
            ITestModuleRegistry registry,
            IPermissionService permissionService)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));

            // 设备调试操作权限
            _canDebugOperate = permissionService.ObservePermission(PermissionType.DeviceDebugOperate)
                .ToProperty(this, x => x.CanDebugOperate);

            _provider.RuntimesInitialized += OnStationsInitialized;
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;

            BuildPanels();
        }

        /// <summary>工位调试卡片集合（按站号升序，1# 工位在左上角；跨模块工位各渲染所属模块卡片）</summary>
        public ObservableCollection<IDeviceDebugStationPanel> Panels { get; } = [];

        /// <summary>调试卡片虚拟化行集合（每行最多 <see cref="StationColumns"/> 张卡片）</summary>
        public ObservableCollection<IReadOnlyList<IDeviceDebugStationPanel>> PanelRows { get; } = [];

        /// <summary>调试卡片网格列数（同类型工位跟该类型主页一行工位数，混合类型最多 3 个；每行不超过 3 张卡片）</summary>
        public int StationColumns
        {
            get => _stationColumns;
            set => this.RaiseAndSetIfChanged(ref _stationColumns, value);
        }

        /// <summary>启动实时刷新（View Loaded 调用；未构建卡片而工位已装配时兜底构建）</summary>
        public void StartRealtime()
        {
            if (Panels.Count == 0 && _provider.Runtimes.Count > 0)
            {
                BuildPanels();
            }

            _refreshTimer ??= CreateRefreshTimer();
            _refreshTimer.Start();
        }

        /// <summary>停止实时刷新（View Unloaded 调用）</summary>
        public void StopRealtime() => _refreshTimer?.Stop();

        private DispatcherTimer CreateRefreshTimer()
        {
            DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(RealtimeRefreshIntervalMs) };
            timer.Tick += OnRefreshTick;
            return timer;
        }

        /// <summary>
        /// 按工位列表重建卡片（构造时与装配完成事件触发）：
        /// 逐个工位经其所属模块描述符创建卡片，非本模块/不支持则跳过（不显示卡片）。
        /// </summary>
        private void BuildPanels()
        {
            foreach (IDeviceDebugStationPanel panel in Panels)
            {
                if (panel is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            Panels.Clear();
            // 按站号升序排布（1# 工位始终在左上角）
            var panelModules = new List<ITestModuleDescriptor>(Panels.Count);
            foreach (IStationRuntime runtime in _provider.Runtimes.OrderBy(r => r.StationNumber))
            {
                ITestModuleDescriptor? module = _registry.Get(runtime.ModuleId);
                if (module is null || !module.SupportsDeviceDebug)
                {
                    continue;
                }

                IDeviceDebugStationPanel? panel = module.CreateDeviceDebugPanel(runtime, App.RootServiceProvider);
                if (panel is not null)
                {
                    Panels.Add(panel);
                    panelModules.Add(module);
                    _ = panel.InitializeAsync();
                }
            }

            // 同一种测试类型：跟随该类型声明的调试页一行工位数；混合类型按 3 封顶；每行不超过 3 张卡片。
            int columnsLimit = 3;
            if (panelModules.Count > 0
                && panelModules.All(m => m.ModuleId == panelModules[0].ModuleId))
            {
                columnsLimit = Math.Min(3, Math.Max(1, panelModules[0].DeviceDebugColumns));
            }

            StationColumns = Math.Clamp(Panels.Count, 1, columnsLimit);
            RebuildPanelRows();
        }

        /// <summary>按当前列数把卡片切分为虚拟化行（避免一次性实例化全部工位调试卡片）。</summary>
        private void RebuildPanelRows()
        {
            PanelRows.Clear();
            if (StationColumns <= 0)
            {
                return;
            }

            for (int i = 0; i < Panels.Count; i += StationColumns)
            {
                int count = Math.Min(StationColumns, Panels.Count - i);
                IDeviceDebugStationPanel[] row = new IDeviceDebugStationPanel[count];
                for (int j = 0; j < count; j++)
                {
                    row[j] = Panels[i + j];
                }
                PanelRows.Add(row);
            }
        }

        /// <summary>装配完成事件（后台线程触发）：切回 UI 线程重建卡片</summary>
        private void OnStationsInitialized(object? sender, EventArgs e)
            => ExecuteOnUIThread(BuildPanels);

        /// <summary>语言切换：刷新各卡片文本（PLC 按钮文本等）</summary>
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "item[]")
            {
                return;
            }

            ExecuteOnUIThread(() =>
            {
                foreach (IDeviceDebugStationPanel panel in Panels)
                {
                    panel.RefreshTexts();
                }
            });
        }

        /// <summary>定时刷新（200ms 限流 + 重入保护；单卡片异常不中断其余刷新与定时器）</summary>
        private void OnRefreshTick(object? sender, EventArgs e)
        {
            if (_refreshing)
            {
                return;
            }

            _refreshing = true;
            try
            {
                foreach (IDeviceDebugStationPanel panel in Panels)
                {
                    try
                    {
                        panel.RefreshRealtime();
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error($"设备调试卡片 {panel.StationName} 实时刷新异常：{ex.Message}", ex, "DeviceDebug", category: LogCategory.Device);
                    }
                }
            }
            finally
            {
                _refreshing = false;
            }
        }
    }
}

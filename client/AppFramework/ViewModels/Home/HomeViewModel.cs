using System.Collections.ObjectModel;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Services;
using ReactiveUI;

namespace AppFramework.ViewModels.Home
{
    /// <summary>
    /// 首页工位宿主 ViewModel：订阅工位编排服务装配完成事件，
    /// 为每个已装配工位构造页面：模块提供自定义主页（复合工位）则优先采用，
    /// 否则回退宿主共享默认 <see cref="StationViewModel"/>；
    /// 并维护布局列数、配置失配提示与空态标志。
    /// </summary>
    public class HomeViewModel : ViewModelBase
    {
        private readonly IStationOrchestrator _orchestrator;
        private readonly IStationViewModelFactory _viewModelFactory;

        private bool _isStationCountMismatch;
        private bool _hasNoStation = true;
        private int _stationColumns = 1;

        public HomeViewModel(IStationOrchestrator orchestrator, IStationViewModelFactory viewModelFactory)
        {
            _orchestrator = orchestrator;
            _viewModelFactory = viewModelFactory;

            // 装配完成事件（后台线程触发 → UI 线程重建工位页集合）
            _orchestrator.StationsInitialized += OnStationsInitialized;

            // 兜底：初始化早于本 VM 构造完成时直接装配
            // （正常时序：VM 随主窗口先行创建，事件后到）
            if (_orchestrator.StationRuntimes.Count > 0)
            {
                RebuildStations();
            }
        }

        /// <summary>工位页面集合（编排服务装配完成后填充；元素为共享默认页或模块自定义主页 VM）</summary>
        public ObservableCollection<object> Stations { get; } = [];

        /// <summary>工位配置数量与已装配数量失配（提示重启生效）</summary>
        public bool IsStationCountMismatch
        {
            get => _isStationCountMismatch;
            set => this.RaiseAndSetIfChanged(ref _isStationCountMismatch, value);
        }

        /// <summary>暂无工位（初始化中或未配置）</summary>
        public bool HasNoStation
        {
            get => _hasNoStation;
            set => this.RaiseAndSetIfChanged(ref _hasNoStation, value);
        }

        /// <summary>工位网格列数（每行最多 4 个工位）</summary>
        public int StationColumns
        {
            get => _stationColumns;
            set => this.RaiseAndSetIfChanged(ref _stationColumns, value);
        }

        private void OnStationsInitialized(object? sender, EventArgs e)
        {
            ExecuteOnUIThread(RebuildStations);
        }

        private void RebuildStations()
        {
            // 旧工位 VM 先退订外部事件（状态机/语言/档案变更），防止事件泄漏
            foreach (object old in Stations)
            {
                (old as IDisposable)?.Dispose();
            }

            Stations.Clear();
            // 按站号升序排布（1# 工位始终在左上角）；运行时列表已由编排服务装配时固定
            var stationModules = new List<ITestModuleDescriptor?>(_orchestrator.StationRuntimes.Count);
            foreach (IStationRuntime runtime in _orchestrator.StationRuntimes
                .OrderBy(r => r.StationNumber))
            {
                // 混合策略：模块自定义主页优先（复合工位），null 则回退宿主共享默认页——构造下沉到容器托管的工位页工厂（G7-7）
                ITestModuleDescriptor? module = _orchestrator.GetStationModule(runtime.StationName);
                stationModules.Add(module);
                Stations.Add(_viewModelFactory.Create(runtime, module));
            }

            HasNoStation = Stations.Count == 0;
            IsStationCountMismatch = _orchestrator.ConfiguredStationCount > 0
                && _orchestrator.ConfiguredStationCount != Stations.Count;
            StationColumns = ComputeStationColumns(Stations.Count, stationModules);
        }

        /// <summary>
        /// 一行工位数：同为一种测试类型时跟该类型声明的 <see cref="IModuleUiContribution.HomeStationColumns"/>，
        /// 混合类型（或存在未识别模块）按 4 封顶。
        /// </summary>
        private static int ComputeStationColumns(int count, IReadOnlyList<ITestModuleDescriptor?> modules)
        {
            int columnsLimit = 4;
            if (modules.Count > 0 && modules[0] is { } first
                && modules.All(m => m is not null && m.ModuleId == first.ModuleId))
            {
                columnsLimit = Math.Max(1, first.HomeStationColumns);
            }

            return Math.Clamp(count, 1, columnsLimit);
        }
    }
}

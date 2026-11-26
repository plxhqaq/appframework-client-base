using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.ViewModels.Home;
using ReactiveUI;

namespace AppFramework.ViewModels
{
    /// <summary>
    /// 硬件连接状态指示灯 ViewModel（DI 单例）。
    /// 1s 轮询统一硬件注册表中全部设备的连接状态（注册表是设备主页与状态栏的共同数据源，
    /// 设备新增/删除即时反映）；集合按「类别优先表 → 未列出的枚举值按声明序追加」自动增量同步，
    /// 新增硬件类别无需改动本 VM（防漏加：曾硬编码 PLC/采集器/扫码枪三类，仪器接入后状态栏无灯）。
    /// 每个指示灯除状态色外还携带设备简易信息（类型 / 状态文本 / 连接时间 / 连接时长 / 最近心跳），
    /// 供底部状态栏点击弹出的连接信息卡片直接绑定（AppFramework.UI 不引用硬件工程，只吃本 VM 暴露的显示值）。
    /// </summary>
    public class HardwareStatusViewModel : ViewModelBase
    {
        internal static readonly SolidColorBrush ConnectedBrush = CreateFrozen(0x2E, 0xCC, 0x71);
        internal static readonly SolidColorBrush DisconnectedBrush = CreateFrozen(0x95, 0xA5, 0xA6);

        private readonly IHardwareRegistry _registry;
        private readonly Dictionary<string, StatusIndicatorViewModel> _indicatorCache = new(StringComparer.Ordinal);

        /// <param name="registry">统一硬件注册表（全部硬件设备状态的数据源）</param>
        public HardwareStatusViewModel(IHardwareRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));

            RefreshIndicators();

            DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => RefreshIndicators();
            timer.Start();

            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>
        /// 类别展示优先表（历史既定顺序：PLC → 采集器 → 扫码枪）。
        /// 不在此表的 <see cref="HardwareCategory"/> 值由 <see cref="DisplayOrder"/> 自动排在表后，
        /// 因此新硬件类别（如仪器）无需登记即有状态灯；想调速序才需要改本表。
        /// </summary>
        private static readonly HardwareCategory[] DisplayPriority =
        [
            HardwareCategory.Plc,
            HardwareCategory.Collector,
            HardwareCategory.Scanner,
        ];

        /// <summary>类别展示全序（优先表 + 按枚举声明序补齐未列出值；进程内只算一次）</summary>
        private static readonly HardwareCategory[] DisplayOrder =
            DisplayPriority
                .Concat(Enum.GetValues<HardwareCategory>().Where(c => !DisplayPriority.Contains(c)))
                .ToArray();

        /// <summary>指示灯集合（按 <see cref="DisplayOrder"/> 分桶，桶内保持注册表相对顺序）</summary>
        public ObservableCollection<StatusIndicatorViewModel> Indicators { get; } = [];

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "item[]")
            {
                return;
            }

            ExecuteOnUIThread(() =>
            {
                foreach (StatusIndicatorViewModel indicator in Indicators)
                {
                    // 卡片里全部字段都是 LanguageManager 取词的派生值，语言切换时整批重通知
                    indicator.RaiseDisplayChanged();
                }
            });
        }

        /// <summary>构建期望序列（按类别全序分桶）并按序增量同步到 <see cref="Indicators"/></summary>
        private void RefreshIndicators()
        {
            IReadOnlyList<IHardwareDevice> devices = _registry.Devices;
            List<StatusIndicatorViewModel> target = [];

            // 自动枚举全部类别（新枚举值经 DisplayOrder 自动尾部接入），免逐类硬编码漏加
            foreach (HardwareCategory category in DisplayOrder)
            {
                AppendCategory(target, devices, category);
            }

            // 按序对齐（位置不匹配时移除重插，末尾裁剪失效项）
            for (int i = 0; i < target.Count; i++)
            {
                if (i < Indicators.Count && ReferenceEquals(Indicators[i], target[i]))
                {
                    continue;
                }

                Indicators.Remove(target[i]);
                Indicators.Insert(i, target[i]);
            }

            while (Indicators.Count > target.Count)
            {
                Indicators.RemoveAt(Indicators.Count - 1);
            }
        }

        /// <summary>追加某类别的全部设备指示灯（保持注册表内相对顺序；缓存键前缀取类别名小写，与旧式 plc/collector/scanner 一致）</summary>
        private void AppendCategory(
            List<StatusIndicatorViewModel> target,
            IReadOnlyList<IHardwareDevice> devices,
            HardwareCategory category)
        {
            string keyPrefix = category.ToString().ToLowerInvariant();
            foreach (IHardwareDevice device in devices)
            {
                if (device.Category != category)
                {
                    continue;
                }

                StatusIndicatorViewModel indicator = GetOrCreate($"{keyPrefix}:{device.Name}", device.Name);
                indicator.ApplyDevice(device);
                target.Add(indicator);
            }
        }

        private StatusIndicatorViewModel GetOrCreate(string key, string name)
        {
            if (!_indicatorCache.TryGetValue(key, out StatusIndicatorViewModel? indicator))
            {
                indicator = new StatusIndicatorViewModel { Key = key, Name = name };
                _indicatorCache[key] = indicator;
            }

            return indicator;
        }

        private static SolidColorBrush CreateFrozen(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// 单个硬件状态指示灯：状态色圆点 + 设备简易连接信息（类型 / 状态 / 连接时间 / 连接时长 / 最近心跳）。
    /// 全部展示值都是（设备实例 + 当前时间 + 当前语言）的派生值，无独立事实源；
    /// ReactiveUI 不会自动通知派生属性，故统一由 <see cref="RaiseDisplayChanged"/> 整批重通知。
    /// </summary>
    public class StatusIndicatorViewModel : ViewModelBase
    {
        /// <summary>无数据占位（与设备主页卡片同一口径）</summary>
        private const string UnavailableText = "—";

        /// <summary>缓存键（{类别小写}:{设备名}，如 plc:main / instrument:TH9110）</summary>
        public string Key { get; init; } = string.Empty;

        private string _name = string.Empty;

        /// <summary>显示名称（设备标识名或本地化名称）</summary>
        public string Name
        {
            get => _name;
            set => this.RaiseAndSetIfChanged(ref _name, value);
        }

        private IHardwareDevice? _device;
        private HardwareConnectionState _state = HardwareConnectionState.Disconnected;
        private DateTimeOffset? _connectedAt;
        private DateTimeOffset? _lastHeartbeatAt;

        /// <summary>当前连接状态（四态，与设备主页同口径）</summary>
        public HardwareConnectionState State => _state;

        /// <summary>已连接/运行中（状态栏旧写法保留的只读视图）</summary>
        public bool IsConnected => _state == HardwareConnectionState.Connected;

        /// <summary>类型显示名（已本地化，取设备的 DisplayTypeKey）</summary>
        public string TypeText => _device is null ? UnavailableText : LanguageManager.Instance[_device.DisplayTypeKey];

        /// <summary>状态文本（已本地化）</summary>
        public string StateText => LanguageManager.Instance[_state switch
        {
            HardwareConnectionState.Connecting => "DH_State_Connecting",
            HardwareConnectionState.Connected => "DH_State_Connected",
            HardwareConnectionState.Error => "DH_State_Error",
            _ => "DH_State_Disconnected",
        }];

        /// <summary>状态色（绿=已连接、黄=连接中、红=错误、灰=未连接）；黄/红直接复用设备卡片的同一对画刷，不另建事实源</summary>
        public System.Windows.Media.Brush StateBrush => _state switch
        {
            HardwareConnectionState.Connected => HardwareStatusViewModel.ConnectedBrush,
            HardwareConnectionState.Connecting => DeviceCardViewModel.ConnectingBrush,
            HardwareConnectionState.Error => DeviceCardViewModel.ErrorBrush,
            _ => HardwareStatusViewModel.DisconnectedBrush,
        };

        /// <summary>状态灯用色（<see cref="StateBrush"/> 的旧调用名，圆点 Fill 用）</summary>
        public System.Windows.Media.Brush StateColor => StateBrush;

        /// <summary>本次连接建立时间（未连接显示 —）</summary>
        public string ConnectedAtText => _connectedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? UnavailableText;

        /// <summary>连接时长（已连接时由 1s 轮询逐秒推进；未连接显示 —）</summary>
        public string DurationText
        {
            get
            {
                if (!IsConnected || _connectedAt is null)
                {
                    return UnavailableText;
                }

                TimeSpan duration = DateTimeOffset.Now - _connectedAt.Value;
                if (duration < TimeSpan.Zero)
                {
                    duration = TimeSpan.Zero;
                }

                return string.Format(
                    LanguageManager.Instance["DH_RuntimeFormat"],
                    (int)duration.TotalDays,
                    duration.Hours,
                    duration.Minutes,
                    duration.Seconds);
            }
        }

        /// <summary>最近一次心跳探测成功时间（未探测/从未成功显示 —）</summary>
        public string HeartbeatText => _lastHeartbeatAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? UnavailableText;

        /// <summary>悬停提示（名称 + 本地化状态文本）</summary>
        public string ToolTip => $"{Name}: {StateText}";

        /// <summary>每拍由宿主 VM 注入设备实例并同步显示值（注册表是设备状态唯一事实源）</summary>
        public void ApplyDevice(IHardwareDevice device)
        {
            _device = device;

            HardwareConnectionState previousState = _state;
            DateTimeOffset? previousConnectedAt = _connectedAt;
            DateTimeOffset? previousHeartbeat = _lastHeartbeatAt;

            _state = device.State;
            _connectedAt = device.ConnectedAt;
            _lastHeartbeatAt = device.LastHeartbeatOkAt;

            bool changed = previousState != _state || previousConnectedAt != _connectedAt || previousHeartbeat != _lastHeartbeatAt;

            // 已连接时连接时长逐秒递增，无论其它值是否变化都要通知；
            // 未连接时本卡片字段全为常量（—），不重复刷新免无谓绑定遍历
            if (changed || IsConnected)
            {
                RaiseDisplayChanged();
            }
        }

        /// <summary>整批重通知全部展示值（数据刷新与语言切换共用；派生属性必须逐个通知，否则绑定不刷新）</summary>
        public void RaiseDisplayChanged()
        {
            this.RaisePropertyChanged(nameof(State));
            this.RaisePropertyChanged(nameof(IsConnected));
            this.RaisePropertyChanged(nameof(StateBrush));
            this.RaisePropertyChanged(nameof(StateColor));
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(TypeText));
            this.RaisePropertyChanged(nameof(ConnectedAtText));
            this.RaisePropertyChanged(nameof(DurationText));
            this.RaisePropertyChanged(nameof(HeartbeatText));
            this.RaisePropertyChanged(nameof(ToolTip));
        }
    }
}

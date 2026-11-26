using System.Collections.ObjectModel;
using System.Windows.Media;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.UI.Notifications;
using AppFramework.View.Home;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Home
{
    /// <summary>
    /// 单个硬件设备卡片 ViewModel：包装 <see cref="IHardwareDevice"/>，
    /// 展示状态灯/连接时间/运行时长/只读参数/内存日志，并提供连接/断开/重连操作。
    /// 状态事件即时刷新（切 UI 线程），运行时长与日志由宿主 DeviceHomeViewModel 的
    /// 1s 定时器统一驱动（日志事件仅置脏标记合并刷新，避免高频 UI 更新）。
    /// </summary>
    public class DeviceCardViewModel : ViewModelBase, IDisposable
    {
        internal static readonly SolidColorBrush ConnectingBrush = CreateFrozen(0xF3, 0x9C, 0x12);
        internal static readonly SolidColorBrush ErrorBrush = CreateFrozen(0xE7, 0x4C, 0x3C);
        internal static readonly SolidColorBrush InfoLogBrush = CreateFrozen(0x60, 0x7D, 0x8B);
        internal static readonly SolidColorBrush WarnLogBrush = CreateFrozen(0xF3, 0x9C, 0x12);
        internal static readonly SolidColorBrush ErrorLogBrush = CreateFrozen(0xE7, 0x4C, 0x3C);

        /// <summary>日志区展示条数（最近 N 条）</summary>
        private const int MaxLogItems = 30;

        private readonly IHardwareDevice _device;
        private readonly IDeviceFunctionWindowRegistry? _windowRegistry;
        private readonly INotificationService _notification;
        private readonly IDeviceFunctionWindowDescriptor? _windowDescriptor;
        private bool _logsDirty = true;
        private bool _disposed;

        // 显示值缓存（与设备实际值比对，避免每秒无谓刷新）
        private HardwareConnectionState _state;
        private DateTimeOffset? _connectedAt;
        private int _logCount = -1;
        private DateTimeOffset? _logLastTimestamp;

        public DeviceCardViewModel(IHardwareDevice device, IDeviceFunctionWindowRegistry? windowRegistry, INotificationService? notification)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _windowRegistry = windowRegistry;
            // 由父 VM 经 DI 注入；缺省回落无状态转发生成器（等价直调 AppMessage），绝不因未注入而丢提示
            _notification = notification ?? new NotificationService();
            _device.StateChanged += OnStateChanged;
            _device.LogAppended += OnLogAppended;

            IObservable<bool> canExecute = this.WhenAnyValue(x => x.IsBusy).Select(busy => !busy);
            ConnectCommand = ReactiveCommand.CreateFromTask(ConnectAsync, canExecute);
            DisconnectCommand = ReactiveCommand.CreateFromTask(DisconnectAsync, canExecute);
            ReconnectCommand = ReactiveCommand.CreateFromTask(ReconnectAsync, canExecute);

            // 功能窗口描述符（按 Category/TypeId 解析一次；无匹配 = 该类别/实现未提供功能页）
            _windowDescriptor = ResolveWindowDescriptor();
            OpenDeviceWindowCommand = ReactiveCommand.Create(OpenDeviceWindow);

            _state = _device.State;
            _connectedAt = _device.ConnectedAt;
            RefreshLogs();
        }

        /// <summary>包装的设备实例（宿主按引用匹配增删）</summary>
        public IHardwareDevice Device => _device;

        /// <summary>实例名</summary>
        public string Name => _device.Name;

        /// <summary>类型显示名（已本地化）</summary>
        public string TypeText => LanguageManager.Instance[_device.DisplayTypeKey];

        /// <summary>硬件类别（卡片顶栏着色）</summary>
        public HardwareCategory Category => _device.Category;

        /// <summary>当前连接状态</summary>
        public HardwareConnectionState State => _device.State;

        /// <summary>已连接（底部按钮行切换：连接 / 断开+重新连接）</summary>
        public bool IsConnected => State == HardwareConnectionState.Connected;

        /// <summary>连接中（按钮行显示进行中提示）</summary>
        public bool IsConnecting => State == HardwareConnectionState.Connecting;

        /// <summary>显示「连接」按钮（未连接/错误时）</summary>
        public bool ShowConnectButton => State is HardwareConnectionState.Disconnected or HardwareConnectionState.Error;

        /// <summary>显示「断开/重新连接」按钮（已连接时）</summary>
        public bool ShowConnectedActions => State == HardwareConnectionState.Connected;

        /// <summary>本设备有已实现的功能窗口描述符（控制卡等预留类别为 false）</summary>
        public bool CanOpenFunctionWindow => _windowDescriptor is not null;

        /// <summary>显示「打开功能窗口」按钮（已连接且有功能页时）</summary>
        public bool ShowOpenWindowButton => IsConnected && CanOpenFunctionWindow;

        private bool _isBusy;

        /// <summary>命令执行中（禁用操作按钮）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        /// <summary>状态文本（已本地化）</summary>
        public string StateText => LanguageManager.Instance[State switch
        {
            HardwareConnectionState.Connecting => "DH_State_Connecting",
            HardwareConnectionState.Connected => "DH_State_Connected",
            HardwareConnectionState.Error => "DH_State_Error",
            _ => "DH_State_Disconnected",
        }];

        /// <summary>状态色（绿=已连接、黄=连接中、红=错误、灰=未连接）</summary>
        public System.Windows.Media.Brush StateBrush => State switch
        {
            HardwareConnectionState.Connected => HardwareStatusViewModel.ConnectedBrush,
            HardwareConnectionState.Connecting => ConnectingBrush,
            HardwareConnectionState.Error => ErrorBrush,
            _ => HardwareStatusViewModel.DisconnectedBrush,
        };

        /// <summary>本次连接建立时间（未连接显示 —）</summary>
        public string ConnectedAtText => _device.ConnectedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—";

        /// <summary>运行时长（已连接时实时刷新；未连接显示 —）</summary>
        public string RuntimeText
        {
            get
            {
                DateTimeOffset? connectedAt = _device.ConnectedAt;
                if (State != HardwareConnectionState.Connected || connectedAt is null)
                {
                    return "—";
                }

                TimeSpan runtime = DateTimeOffset.Now - connectedAt.Value;
                if (runtime < TimeSpan.Zero)
                {
                    runtime = TimeSpan.Zero;
                }

                return string.Format(
                    LanguageManager.Instance["DH_RuntimeFormat"],
                    (int)runtime.TotalDays,
                    runtime.Hours,
                    runtime.Minutes,
                    runtime.Seconds);
            }
        }

        /// <summary>只读配置参数快照</summary>
        public IReadOnlyList<HardwareConfigItem> ConfigurationItems => _device.ConfigurationSnapshot;

        /// <summary>最近日志条目（最多 30 条，脏标记合并重建）</summary>
        public ObservableCollection<DeviceLogItemViewModel> LogItems { get; } = [];

        /// <summary>连接</summary>
        public ReactiveCommand<RxVoid, RxVoid> ConnectCommand { get; }

        /// <summary>断开</summary>
        public ReactiveCommand<RxVoid, RxVoid> DisconnectCommand { get; }

        /// <summary>重新连接（断开 + 短延迟 + 连接）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ReconnectCommand { get; }

        /// <summary>打开设备功能窗口（非模态，经注册表解析描述符产出内容 VM）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenDeviceWindowCommand { get; }

        /// <summary>宿主 1s 定时器统一刷新（运行时长 + 状态兜底 + 日志脏刷新）</summary>
        public void RefreshFromDevice()
        {
            RefreshStatus();

            if (State == HardwareConnectionState.Connected)
            {
                this.RaisePropertyChanged(nameof(RuntimeText));
            }

            if (_logsDirty)
            {
                RefreshLogs();
            }
        }

        /// <summary>语言切换时刷新本地化文本</summary>
        public void RefreshLanguage()
        {
            this.RaisePropertyChanged(nameof(TypeText));
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(RuntimeText));
        }

        private void OnStateChanged(object? sender, HardwareStateChangedEventArgs e)
        {
            // 可能在任意线程触发，切回 UI 线程即时刷新
            ExecuteOnUIThread(RefreshStatus);
        }

        private void OnLogAppended(object? sender, HardwareLogEntry e) => _logsDirty = true;

        /// <summary>状态/连接时间兜底刷新（事件即时触发 + 定时器周期兜底，值比对避免无谓通知）</summary>
        private void RefreshStatus()
        {
            HardwareConnectionState state = _device.State;
            DateTimeOffset? connectedAt = _device.ConnectedAt;

            if (state == _state && connectedAt == _connectedAt)
            {
                return;
            }

            _state = state;
            _connectedAt = connectedAt;
            this.RaisePropertyChanged(nameof(State));
            this.RaisePropertyChanged(nameof(IsConnected));
            this.RaisePropertyChanged(nameof(IsConnecting));
            this.RaisePropertyChanged(nameof(ShowConnectButton));
            this.RaisePropertyChanged(nameof(ShowConnectedActions));
            this.RaisePropertyChanged(nameof(ShowOpenWindowButton));
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(StateBrush));
            this.RaisePropertyChanged(nameof(ConnectedAtText));
            this.RaisePropertyChanged(nameof(RuntimeText));
        }

        /// <summary>日志脏刷新（增量比对，重建最近 30 条视图条目）</summary>
        private void RefreshLogs()
        {
            _logsDirty = false;

            IReadOnlyList<HardwareLogEntry> entries = _device.LogEntries;
            int count = entries.Count;
            DateTimeOffset? lastTimestamp = count > 0 ? entries[count - 1].Timestamp : null;

            if (count == _logCount && lastTimestamp == _logLastTimestamp)
            {
                return;
            }

            _logCount = count;
            _logLastTimestamp = lastTimestamp;

            LogItems.Clear();
            int start = Math.Max(0, count - MaxLogItems);
            for (int i = start; i < count; i++)
            {
                LogItems.Add(new DeviceLogItemViewModel(entries[i]));
            }
        }

        private async Task ConnectAsync()
        {
            IsBusy = true;
            try
            {
                bool ok = await _device.ConnectAsync();
                if (ok)
                {
                    _notification.Success(string.Format(LanguageManager.Instance["DH_ConnectSuccess"], Name));
                }
                else
                {
                    _notification.Warning(string.Format(LanguageManager.Instance["DH_ConnectFailed"], Name));
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DH_ConnectFailed"], Name));
                AppLogger.Error($"设备 {Name} 连接操作异常", ex, "DeviceHome", category: LogCategory.Device);
            }
            finally
            {
                IsBusy = false;
                RefreshStatus();
            }
        }

        private async Task DisconnectAsync()
        {
            IsBusy = true;
            try
            {
                await _device.DisconnectAsync();
                _notification.Info(string.Format(LanguageManager.Instance["DH_DisconnectDone"], Name));
            }
            catch (Exception ex)
            {
                AppLogger.Error($"设备 {Name} 断开操作异常", ex, "DeviceHome", category: LogCategory.Device);
            }
            finally
            {
                IsBusy = false;
                RefreshStatus();
            }
        }

        private async Task ReconnectAsync()
        {
            IsBusy = true;
            try
            {
                await _device.DisconnectAsync();
                await Task.Delay(500);
                bool ok = await _device.ConnectAsync();
                if (ok)
                {
                    _notification.Success(string.Format(LanguageManager.Instance["DH_ConnectSuccess"], Name));
                }
                else
                {
                    _notification.Warning(string.Format(LanguageManager.Instance["DH_ConnectFailed"], Name));
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DH_ConnectFailed"], Name));
                AppLogger.Error($"设备 {Name} 重新连接操作异常", ex, "DeviceHome", category: LogCategory.Device);
            }
            finally
            {
                IsBusy = false;
                RefreshStatus();
            }
        }

        /// <summary>经宿主注册表解析本设备的功能窗口描述符（服务未就绪/无匹配时返回 null）。</summary>
        private IDeviceFunctionWindowDescriptor? ResolveWindowDescriptor()
        {
            try
            {
                return _windowRegistry?.Resolve(_device.Category, _device.TypeId);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"设备 {Name} 功能窗口描述符解析异常", ex, "DeviceHome", category: LogCategory.Device);
                return null;
            }
        }

        /// <summary>打开功能窗口：描述符产出内容 VM → 外壳窗非模态承载（隐式模板渲染 View）。</summary>
        private void OpenDeviceWindow()
        {
            IServiceProvider? services = App.RootServiceProvider;
            if (_windowDescriptor is null || services is null)
            {
                _notification.Info(LanguageManager.Instance["DH_DeviceWindowNotImplemented"]);
                return;
            }

            object? content;
            try
            {
                content = _windowDescriptor.CreateViewModel(_device, services);
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DH_OpenWindowFailed"], Name));
                AppLogger.Error($"设备 {Name} 功能窗口内容创建异常", ex, "DeviceHome", category: LogCategory.Device);
                return;
            }

            if (content is null)
            {
                _notification.Info(LanguageManager.Instance["DH_DeviceWindowNotImplemented"]);
                return;
            }

            string title = $"{Name} · {LanguageManager.Instance[_device.DisplayTypeKey]}";
            var window = new DeviceFunctionWindow(title, content);

            // 刻意不设 Owner：WPF 中被拥有的窗口永远无法被其 Owner 覆盖（Owned 窗恒在 Owner 之上），
            // 会使功能页看起来“强制置顶”、无法让主窗口盖到它上方。设为独立顶层窗口后，
            // 叠加次序交由窗口自身的 Topmost（标题栏置顶按钮控制）决定：未置顶时主窗口可盖住它。
            window.Show();
        }

        private static SolidColorBrush CreateFrozen(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>解除设备事件订阅（卡片从宿主集合移除时调用）</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _device.StateChanged -= OnStateChanged;
            _device.LogAppended -= OnLogAppended;
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>单条设备日志展示条目（时间 + 级别色 + 消息）</summary>
    public sealed class DeviceLogItemViewModel
    {
        public DeviceLogItemViewModel(HardwareLogEntry entry)
        {
            TimeText = entry.Timestamp.ToString("HH:mm:ss");
            Message = entry.Message;
            LevelBrush = entry.Level switch
            {
                HardwareLogLevel.Warn => DeviceCardViewModel.WarnLogBrush,
                HardwareLogLevel.Error => DeviceCardViewModel.ErrorLogBrush,
                _ => DeviceCardViewModel.InfoLogBrush,
            };
        }

        /// <summary>记录时间（HH:mm:ss）</summary>
        public string TimeText { get; }

        /// <summary>日志消息</summary>
        public string Message { get; }

        /// <summary>级别色（信息灰、警告黄、错误红）</summary>
        public System.Windows.Media.Brush LevelBrush { get; }
    }
}

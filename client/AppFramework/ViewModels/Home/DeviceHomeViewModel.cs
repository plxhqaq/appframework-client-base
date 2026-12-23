using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Manager;
using AppFramework.UI.Notifications;
using ReactiveUI;

namespace AppFramework.ViewModels.Home
{
    /// <summary>
    /// 设备主页 ViewModel（DI 单例）：以卡片网格展示统一硬件注册表中的全部设备
    /// （状态/连接时间/运行时长/只读参数/内存日志，支持连接/断开/重连）。
    /// 注册表是唯一数据源，设备增删（热重载）即时反映到卡片集合；
    /// 单个 1s 定时器统一驱动全部卡片刷新（运行时长、状态兜底、日志脏合并），避免多定时器 UI 抖动。
    /// </summary>
    public class DeviceHomeViewModel : ViewModelBase, IDisposable
    {
        private const double CardHorizontalMargin = 10;
        private const double MinCardWidth = 420;
        private const double MaxCardWidth = 560;
        private const double MinCardFootprint = MinCardWidth + CardHorizontalMargin * 2;

        private readonly IHardwareRegistry _registry;
        private readonly IDeviceFunctionWindowRegistry _windowRegistry;
        private readonly INotificationService _notification;
        private readonly DispatcherTimer _refreshTimer;
        private bool _disposed;
        private double _availableWidth;
        private double _cardWidth = MinCardWidth;
        private int _cardColumns = 1;

        /// <param name="registry">统一硬件注册表（全部硬件设备的数据源）</param>
        /// <param name="windowRegistry">设备功能窗口注册表（下传给卡片，替代卡片内的服务定位器解析）</param>
        /// <param name="notification">轻提示服务（下传给卡片，替代卡片内的静态 AppMessage 直调）</param>
        public DeviceHomeViewModel(IHardwareRegistry registry, IDeviceFunctionWindowRegistry windowRegistry, INotificationService notification)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _windowRegistry = windowRegistry ?? throw new ArgumentNullException(nameof(windowRegistry));
            _notification = notification ?? throw new ArgumentNullException(nameof(notification));

            foreach (IHardwareDevice device in _registry.Devices)
            {
                AddCard(device);
            }

            _registry.DeviceAdded += OnDeviceAdded;
            _registry.DeviceRemoved += OnDeviceRemoved;

            _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            _refreshTimer.Tick += (_, _) => RefreshCards();
            _refreshTimer.Start();

            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>设备卡片集合（按注册表内顺序）</summary>
        public ObservableCollection<DeviceCardViewModel> Cards { get; } = [];

        /// <summary>虚拟化行集合（按当前可用宽度每行切分若干张卡片，供外层面板按行虚拟化）</summary>
        public ObservableCollection<IReadOnlyList<object>> CardRows { get; } = [];

        /// <summary>设备卡片宽度（随滚动区可用宽度与卡片数量在 420–560 间自适应）</summary>
        public double CardWidth
        {
            get => _cardWidth;
            private set => this.RaiseAndSetIfChanged(ref _cardWidth, value, nameof(CardWidth));
        }

        /// <summary>按滚动区可用宽度与当前卡片数更新每行卡片数与卡片宽度</summary>
        public void SetCardColumns(double availableWidth)
        {
            _availableWidth = Math.Max(0, availableWidth);
            UpdateCardLayout(rebuildRows: false);
        }

        private void UpdateCardLayout(bool rebuildRows)
        {
            int maxColumns = _availableWidth > 0
                ? Math.Max(1, (int)(_availableWidth / MinCardFootprint))
                : 1;
            int columns = Math.Clamp(Cards.Count, 1, maxColumns);
            CardWidth = _availableWidth > 0
                ? Math.Clamp(_availableWidth / columns - CardHorizontalMargin * 2, MinCardWidth, MaxCardWidth)
                : MinCardWidth;
            if (!rebuildRows && columns == _cardColumns)
            {
                return;
            }

            _cardColumns = columns;
            RebuildCardRows();
        }

        private void RebuildCardRows()
        {
            CardRows.Clear();
            for (int i = 0; i < Cards.Count; i += _cardColumns)
            {
                int count = Math.Min(_cardColumns, Cards.Count - i);
                object[] row = new object[count];
                for (int j = 0; j < count; j++)
                {
                    row[j] = Cards[i + j];
                }
                CardRows.Add(row);
            }
        }

        /// <summary>无任何硬件设备（空态提示去硬件设置添加）</summary>
        public bool IsEmpty => Cards.Count == 0;

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "item[]")
            {
                return;
            }

            ExecuteOnUIThread(() =>
            {
                foreach (DeviceCardViewModel card in Cards)
                {
                    card.RefreshLanguage();
                }
            });
        }

        /// <summary>1s 定时器统一刷新全部卡片</summary>
        private void RefreshCards()
        {
            if (_disposed)
            {
                return;
            }

            foreach (DeviceCardViewModel card in Cards)
            {
                card.RefreshFromDevice();
            }
        }

        private void OnDeviceAdded(object? sender, IHardwareDevice device)
        {
            // 可能在任意线程触发（热重载后台任务），切 UI 线程
            ExecuteOnUIThread(() => AddCard(device));
        }

        private void OnDeviceRemoved(object? sender, IHardwareDevice device)
        {
            ExecuteOnUIThread(() => RemoveCard(device));
        }

        private void AddCard(IHardwareDevice device)
        {
            if (_disposed || Cards.Any(c => ReferenceEquals(c.Device, device)))
            {
                return;
            }

            Cards.Add(new DeviceCardViewModel(device, _windowRegistry, _notification));
            UpdateCardLayout(rebuildRows: true);
            this.RaisePropertyChanged(nameof(IsEmpty));
        }

        private void RemoveCard(IHardwareDevice device)
        {
            DeviceCardViewModel? card = Cards.FirstOrDefault(c => ReferenceEquals(c.Device, device));
            if (card is null)
            {
                return;
            }

            card.Dispose();
            Cards.Remove(card);
            UpdateCardLayout(rebuildRows: true);
            this.RaisePropertyChanged(nameof(IsEmpty));
        }

        /// <summary>停止刷新定时器并解除注册表/语言事件订阅</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _refreshTimer.Stop();
            _registry.DeviceAdded -= OnDeviceAdded;
            _registry.DeviceRemoved -= OnDeviceRemoved;
            LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;

            // 级联释放仍留在集合里的卡片（各自订阅了设备 StateChanged/LogAppended，
            // 与 RemoveCard 路径对齐；此前仅解了宿主自身订阅，卡片事件会在销毁后悬挂）
            foreach (DeviceCardViewModel card in Cards)
            {
                card.Dispose();
            }

            Cards.Clear();
            CardRows.Clear();
            GC.SuppressFinalize(this);
        }
    }
}

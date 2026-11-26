using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 一条右下角硬件报警的显示模型（只承载"看得见的信息"，去重与计时都在 <see cref="AlarmCenter"/>）。
    /// 与顶部提示的 <see cref="ToastItem"/> 相仿，但多出去重主键、工位名与「是否显示确认按钮」三要素。
    /// </summary>
    public sealed class AlarmItem : INotifyPropertyChanged
    {
        private static int _nextId;

        private bool _isClosing;
        private AppMessageLevel _level;
        private string _stationName;
        private string _message;

        public AlarmItem(string key, AppMessageLevel level, string stationName, string message, bool showAckButton, bool sticky = false, TimeSpan? holdDuration = null, bool copyable = false)
        {
            Id = System.Threading.Interlocked.Increment(ref _nextId);
            Key = key;
            _level = level;
            _stationName = stationName;
            _message = message;
            ShowAckButton = showAckButton;
            Sticky = sticky;
            HoldDuration = holdDuration;
            Copyable = copyable;
        }

        /// <summary>自增标识，仅用于日志与调试定位（集合移除与去重不依赖它）</summary>
        public int Id { get; }

        /// <summary>去重主键（同键再次触发只重置计时、不新增条目）</summary>
        public string Key { get; }

        /// <summary>级别（复用提示级别口径配色：Warning→警告色、Error→危险色）</summary>
        public AppMessageLevel Level
        {
            get => _level;
            set
            {
                if (_level == value)
                {
                    return;
                }

                _level = value;
                OnPropertyChanged();
            }
        }

        /// <summary>报警所属工位（卡片标题栏显示，与报警文本分开承载）</summary>
        public string StationName
        {
            get => _stationName;
            set
            {
                if (_stationName == value)
                {
                    return;
                }

                _stationName = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// 报警文本（模块侧硬编码，与设备页地址描述同源）。
        /// 可写：同 Key 再次上报且正文变化时由 <see cref="AlarmCenter"/> 就地更新，
        /// 使常驻卡片始终等于最后一次权威判定（如授权续期后剩余天数随之变长）。
        /// </summary>
        public string Message
        {
            get => _message;
            set
            {
                if (_message == value)
                {
                    return;
                }

                _message = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// 是否显示「确认」按钮（Error=true）。两档现在都会自动消失，
        /// 差别只在停留时长（Error 更久）与是否给出确认动作供人工提前关闭。
        /// </summary>
        public bool ShowAckButton { get; }

        /// <summary>
        /// 是否粘滞（不自动关闭）。true 时起卡后不起自动消失计时器，
        /// 仅由「确认」/关闭叉移除——用于落盘失败等需人工确认已处理的严重回执。
        /// </summary>
        public bool Sticky { get; }

        /// <summary>
        /// 自定义停留时长（非 null 时覆盖按等级的默认自动消失时长）。
        /// 扫码回执传 3s；null 则按档位取 Warning/Error 默认。粘滞卡片不受此影响（不起计时）。
        /// </summary>
        public TimeSpan? HoldDuration { get; }

        /// <summary>
        /// 是否可点击复制正文（扫码=true：点击卡片把序列号写入剪贴板）。
        /// </summary>
        public bool Copyable { get; }

        /// <summary>
        /// 是否正在退场。置 true 只发通知，不改可见性 ——
        /// 显隐由模板里的 Opacity 动画承载（与 <see cref="ToastItem.IsClosing"/> 同构）。
        /// </summary>
        public bool IsClosing
        {
            get => _isClosing;
            set
            {
                if (_isClosing == value)
                {
                    return;
                }

                _isClosing = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string propertyName = "")
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

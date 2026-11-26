using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 一条顶部提示的显示模型（只承载"看得见的信息"，不含定时器与业务）。
    /// </summary>
    public sealed class ToastItem : INotifyPropertyChanged
    {
        private static int _nextId;

        private bool _isClosing;
        private bool _isHovered;

        public ToastItem(AppMessageLevel level, string message)
        {
            Id = System.Threading.Interlocked.Increment(ref _nextId);
            Level = level;
            Message = message;
        }

        /// <summary>自增标识，仅用于日志与调试定位（集合移除靠引用比较，不依赖它）</summary>
        public int Id { get; }

        /// <summary>提示级别，决定左侧状态色条与图标</summary>
        public AppMessageLevel Level { get; }

        /// <summary>提示文本</summary>
        public string Message { get; }

        /// <summary>
        /// 是否正在退场。置 true 只发通知，不改可见性 ——
        /// 显隐由模板里的 Opacity 动画承载，绑 Visibility 的话退场动画会被直接切掉（做不出"淡出上滑"）。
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

        /// <summary>
        /// 鼠标是否正停在本条提示上（由宿主卡片的 MouseEnter/MouseLeave 置位）。
        /// 语义是"计时不暂停、只延后关闭"：到期时若为 true，<see cref="ToastCenter"/> 不开始退场，
        /// 而是挂起等鼠标移开；本属性只承载状态，判定与定时器都在 ToastCenter 里。
        /// </summary>
        public bool IsHovered
        {
            get => _isHovered;
            set
            {
                if (_isHovered == value)
                {
                    return;
                }

                _isHovered = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string propertyName = "")
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

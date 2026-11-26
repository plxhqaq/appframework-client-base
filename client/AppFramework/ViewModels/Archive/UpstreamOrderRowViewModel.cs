using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 曲线合并节点「上游输入顺序」行：展示某条上游曲线在当前 InputIds 中的位置与名称。
    /// 顺序调整由宿主列表的拖拽行为发起（命令是 <see cref="GraphNodeViewModel.ReorderUpstreamCommand"/>），
    /// 行自身不再提供上移/下移按钮，只在拖动换位后接收新的序号。
    /// </summary>
    public class UpstreamOrderRowViewModel : ViewModelBase
    {
        private int _order;

        /// <summary>上游节点名（显示用）</summary>
        public string DisplayName { get; }

        /// <summary>
        /// 当前合并序号（1 基）。拖动换位后由宿主按新下标整体重写，
        /// 故必须是可通知属性：行实例在拖动期间不重建，序号只能靠通知更新。
        /// </summary>
        public int Order
        {
            get => _order;
            set => this.RaiseAndSetIfChanged(ref _order, value);
        }

        public UpstreamOrderRowViewModel(string displayName, int order)
        {
            DisplayName = displayName;
            _order = order;
        }
    }
}

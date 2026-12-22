using System.Collections.ObjectModel;
using System.ComponentModel;

namespace AppFramework.UI.Controls.Models
{
    /// <summary>
    /// 侧栏菜单顶层分组模型：由 ViewModel 构建（标题已完成本地化），控件仅负责展示。
    ///
    /// 【搜索态字段与数据字段的分工】
    /// <see cref="Items"/> 永远保存全量子项，过滤只改 <see cref="MatchedItems"/> 指向哪个集合、
    /// 以及 <see cref="IsMatched"/> 显不显示本组，从不增删 Items 的元素：
    /// 菜单项对象全程唯一，选中态同步与 SelectCommand 参数一致性都不受搜索影响。
    /// 搜索态由宿主（SideBarControl.ApplyFilter）写入，本模型只提供状态位，不认识关键词与匹配规则。
    /// </summary>
    public class SideMenuGroupModel : INotifyPropertyChanged
    {
        private string _key = string.Empty;
        private string _header = string.Empty;
        private string _icon = string.Empty;
        private bool _isExpanded = true;
        private bool _isMatched = true;
        private bool _isSearching;
        private IEnumerable<SideMenuNodeModel> _matchedItems;

        public SideMenuGroupModel()
        {
            // 非搜索态直接指向 Items 同一实例（不是副本）：未过滤时视图侧不需要知道“过滤”这件事的存在
            _matchedItems = Items;
        }

        /// <summary>组标识（菜单重建时用于保留展开状态）</summary>
        public string Key
        {
            get => _key;
            set => SetField(ref _key, value);
        }

        /// <summary>本地化标题</summary>
        public string Header
        {
            get => _header;
            set => SetField(ref _header, value);
        }

        /// <summary>图标字形</summary>
        public string Icon
        {
            get => _icon;
            set => SetField(ref _icon, value);
        }

        /// <summary>是否展开子菜单项（默认展开，允许手动收起）</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetField(ref _isExpanded, value);
        }

        /// <summary>子菜单项（全量，永不被过滤改写）</summary>
        public ObservableCollection<SideMenuNodeModel> Items { get; set; } = [];

        /// <summary>本组是否显示（搜索态下无命中项时由宿主置 false，整组连同标题一起折叠不占位）</summary>
        public bool IsMatched
        {
            get => _isMatched;
            set => SetField(ref _isMatched, value);
        }

        /// <summary>当前是否处于搜索态（决定子项是否显示所属组名副标题）</summary>
        public bool IsSearching
        {
            get => _isSearching;
            set => SetField(ref _isSearching, value);
        }

        /// <summary>
        /// 子菜单项的显示集合：非搜索态 = <see cref="Items"/> 同一实例，搜索态 = 命中项列表（顺序沿用 Items）。
        /// 【必须是 ICollection】子菜单容器的展开高度由 ItemCountToHeightConverter 按 Count 换算，
        /// 该转换器只认 ICollection —— 赋 LINQ 的 Where 结果（延迟序列、非 ICollection）会被算成 0 项、整组高度归零。
        /// </summary>
        public IEnumerable<SideMenuNodeModel> MatchedItems
        {
            get => _matchedItems;
            set => SetField(ref _matchedItems, value);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            if (!EqualityComparer<T>.Default.Equals(field, value))
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }
}

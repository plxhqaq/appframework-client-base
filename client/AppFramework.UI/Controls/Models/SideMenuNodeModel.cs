using System.Collections.ObjectModel;
using System.ComponentModel;

namespace AppFramework.UI.Controls.Models
{
    /// <summary>
    /// 侧栏菜单节点模型（递归结构，Items 为空表示叶子项）。
    /// Key 为导航键（SelectCommand 参数），选中态由 ViewModel 同步。
    /// </summary>
    public class SideMenuNodeModel : INotifyPropertyChanged
    {
        private string _key = string.Empty;
        private string _header = string.Empty;
        private string _icon = string.Empty;
        private string _searchSubtitle = string.Empty;
        private bool _isSelected;

        /// <summary>导航键（点击时作为 SelectCommand 参数）</summary>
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

        /// <summary>是否选中（单选，由 ViewModel 同步；页面不在菜单中时全部清除）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetField(ref _isSelected, value);
        }

        /// <summary>
        /// 搜索态副标题（命中项所属组名），由宿主过滤逻辑赋值；空串 = 非搜索态，模板据此收起第二行。
        /// 不用绑定绕弯（叶子行内反向找父组 DataContext）：祖先定位在本控件的嵌套模板里不稳定，
        /// 且副标题本来就是过滤时一次性算好的展示数据，写在模型上最直白。
        /// 不单独再加一个 bool 开关：副标题文本为空与不显示第二行同义，多一个开关就多一份不同步。
        /// </summary>
        public string SearchSubtitle
        {
            get => _searchSubtitle;
            set => SetField(ref _searchSubtitle, value);
        }

        /// <summary>
        /// 本页面上会出现的语言资源键（由宿主从各 View 的 BAML 扫出，见 AppFramework.Services.PageTextIndex）。
        /// 搜索因此能按“页面正文”而非只按“菜单标题”命中；文案值在命中那一刻才按当前语言取，
        /// 所以切语言不需要重建索引。未建索引（宿主还没用到）时为空集合 = 退化成只匹配标题。
        /// </summary>
        public IReadOnlyList<string> PageTextKeys { get; set; } = [];

        /// <summary>子节点（多级菜单预留；当前数据为两级）</summary>
        public ObservableCollection<SideMenuNodeModel> Items { get; set; } = [];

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

using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 列表参数行（DoubleList/PointList/FileList 条目化输入）：
    /// 文本变化实时触发所属 <see cref="ToolParameterItemViewModel"/> 整体序列化写回。
    /// </summary>
    public class ToolParameterListItemViewModel : ViewModelBase
    {
        private readonly ToolParameterItemViewModel _owner;
        private string _text = string.Empty;

        /// <summary>行文本（数值列表：单个数字；点列表："x,y"；文件列表：文件路径）</summary>
        public string Text
        {
            get => _text;
            set
            {
                value ??= string.Empty;
                if (_text == value)
                {
                    return;
                }
                _text = value;
                this.RaisePropertyChanged(nameof(Text));
                this.RaisePropertyChanged(nameof(NumericValue));
                _owner.CommitListItems();
            }
        }

        /// <summary>行数值（DoubleList 行用 NumericUpDown 编辑；非法文本回退 null）</summary>
        public double? NumericValue
        {
            get => double.TryParse(_text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed) ? parsed : null;
            set
            {
                if (value is not null)
                {
                    Text = value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }

        /// <summary>创建列表行（初始值直接赋字段，不触发写回）</summary>
        public ToolParameterListItemViewModel(ToolParameterItemViewModel owner, string text = "")
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _text = text;
        }
    }
}

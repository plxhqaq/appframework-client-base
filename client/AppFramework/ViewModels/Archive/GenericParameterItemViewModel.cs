using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 通用键值参数行（工具未登记参数目录时的兜底编辑：键名/值均为字符串）。
    /// 键名变更时迁移 Parameters 键；值变化实时写回。
    /// </summary>
    public class GenericParameterItemViewModel : ViewModelBase
    {
        private readonly GraphNodeViewModel _owner;
        private string _key;
        private string _valueText;

        /// <summary>参数键（变更时迁移 Parameters 键名）</summary>
        public string Key
        {
            get => _key;
            set
            {
                value ??= string.Empty;
                if (_key == value)
                {
                    return;
                }

                if (_key.Length > 0)
                {
                    _owner.Node.Parameters.Remove(_key);
                }
                _key = value;
                if (value.Length > 0)
                {
                    _owner.Node.Parameters[value] = _valueText;
                }
                this.RaisePropertyChanged(nameof(Key));
                _owner.NotifyDirty();
            }
        }

        /// <summary>参数值（字符串形式写回）</summary>
        public string ValueText
        {
            get => _valueText;
            set
            {
                value ??= string.Empty;
                if (_valueText == value)
                {
                    return;
                }
                _valueText = value;
                if (_key.Length > 0)
                {
                    _owner.Node.Parameters[_key] = value;
                }
                this.RaisePropertyChanged(nameof(ValueText));
                _owner.NotifyDirty();
            }
        }

        /// <summary>
        /// 创建通用键值参数行。
        /// </summary>
        public GenericParameterItemViewModel(GraphNodeViewModel owner, string key, string valueText)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _key = key;
            _valueText = valueText;
        }
    }
}

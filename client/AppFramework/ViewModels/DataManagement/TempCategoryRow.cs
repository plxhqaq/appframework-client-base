using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AppFramework.ViewModels.DataManagement
{
    /// <summary>临时数据分类行（数据管理页临时数据区展示与勾选清理用）</summary>
    public sealed class TempCategoryRow : INotifyPropertyChanged
    {
        private bool _isSelected;

        /// <summary>分类键（Temp 下一级子目录名，兼作清理定位）</summary>
        public required string Key { get; init; }

        /// <summary>分类目录绝对路径</summary>
        public required string FullPath { get; init; }

        /// <summary>本地化显示名（缺映射时回退目录名）</summary>
        public required string CategoryName { get; init; }

        /// <summary>大小显示文本（复用 <c>FormatSize</c> 口径）</summary>
        public required string SizeText { get; init; }

        /// <summary>文件总数</summary>
        public int FileCount { get; init; }

        /// <summary>是否为更新器持有分类（UpdateStage / UpdateBackup）：清理前需二次确认</summary>
        public bool IsUpdaterOwned { get; init; }

        /// <summary>是否勾选参与清理</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                {
                    return;
                }

                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

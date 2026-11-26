using System.ComponentModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>取码方式下拉选项：Mode 为持久化值，DisplayName 依资源键随语言切换实时刷新</summary>
    public sealed class CodeRoutingModeOption : INotifyPropertyChanged
    {
        public CodeRoutingModeOption(ScanCodeRoutingMode mode, string displayNameKey)
        {
            Mode = mode;
            DisplayNameKey = displayNameKey;
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>持久化值</summary>
        public ScanCodeRoutingMode Mode { get; }

        /// <summary>显示名资源键</summary>
        public string DisplayNameKey { get; }

        /// <summary>本地化显示名（随语言切换刷新）</summary>
        public string DisplayName => LanguageManager.Instance[DisplayNameKey];

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }
}

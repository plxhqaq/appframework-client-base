using System.ComponentModel;
using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>插件类型下拉选项：TypeId 为持久化值，DisplayName 依资源键随语言切换实时刷新</summary>
    public sealed class PluginTypeOption : INotifyPropertyChanged
    {
        public PluginTypeOption(string typeId, string displayNameKey)
        {
            TypeId = typeId;
            DisplayNameKey = displayNameKey;
            // 宿主 ViewModel 为单例，选项列表仅构建一次，订阅随应用生命周期常驻（无泄漏）
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>持久化值</summary>
        public string TypeId { get; }

        /// <summary>显示名资源键</summary>
        public string DisplayNameKey { get; }

        /// <summary>本地化显示名（随语言切换刷新）</summary>
        public string DisplayName => LanguageManager.Instance[DisplayNameKey];

        public event PropertyChangedEventHandler? PropertyChanged;

        // LanguageManager 仅在切换语言时发通知，直接刷新显示名
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }
}

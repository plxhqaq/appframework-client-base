using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Home
{
    /// <summary>
    /// 首页测试类型分组：同一测试类型的多个独立平台工位（如子工站 1/2）聚合到一个类型区块下展示，
    /// 仅影响排布，不改变各工位独立运行时/档案/硬件的隔离语义。
    /// </summary>
    public sealed class HomeStationGroupViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly ILanguageProvider _language;

        public HomeStationGroupViewModel(string moduleId, string displayNameKey, ILanguageProvider language)
        {
            ModuleId = moduleId;
            DisplayNameKey = displayNameKey;
            _language = language ?? throw new ArgumentNullException(nameof(language));
            _language.PropertyChanged += OnLanguageChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string ModuleId { get; }

        public string DisplayNameKey { get; }

        public ObservableCollection<object> Items { get; } = [];

        /// <summary>区块内工位排列列数：按工位数量自适应（1→1 列，2 个及以上按最多 2 列并排子工站卡片）。</summary>
        public int Columns => Math.Clamp(Items.Count, 1, 2);

        public string Title => _language[DisplayNameKey];

        internal void NotifyItemsChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Columns)));
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "item[]")
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            }
        }

        public void Dispose()
        {
            _language.PropertyChanged -= OnLanguageChanged;
        }
    }
}

using System.ComponentModel;
using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Logging
{
    /// <summary>
    /// 时间快捷区间。自定义由起止时间框直接表达，不参与快捷项换算。
    /// </summary>
    public enum LogRangePreset
    {
        /// <summary>今天 0 点到现在</summary>
        Today,

        /// <summary>近 3 天</summary>
        Last3Days,

        /// <summary>近 7 天</summary>
        Last7Days,

        /// <summary>近 30 天</summary>
        Last30Days,

        /// <summary>自定义（用户自己改起止时间）</summary>
        Custom
    }

    /// <summary>
    /// 时间快捷下拉项：显示名随语言切换实时刷新（与 <c>CodeRoutingModeOption</c> 同一范式）。
    /// </summary>
    public sealed class LogRangePresetOption : INotifyPropertyChanged
    {
        private readonly string _displayNameKey;

        public LogRangePresetOption(LogRangePreset preset, string displayNameKey)
        {
            Preset = preset;
            _displayNameKey = displayNameKey;
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>对应的快捷区间</summary>
        public LogRangePreset Preset { get; }

        /// <summary>本地化显示名</summary>
        public string DisplayName => LanguageManager.Instance[_displayNameKey];

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));

        /// <summary>
        /// 全部快捷项（顺序即下拉顺序）。选项为应用级常量，随进程常驻，无释放诉求。
        /// </summary>
        public static IReadOnlyList<LogRangePresetOption> All { get; } =
        [
            new(LogRangePreset.Today, "LOG_Range_Today"),
            new(LogRangePreset.Last3Days, "LOG_Range_3Days"),
            new(LogRangePreset.Last7Days, "LOG_Range_7Days"),
            new(LogRangePreset.Last30Days, "LOG_Range_30Days"),
            new(LogRangePreset.Custom, "LOG_Range_Custom")
        ];
    }
}

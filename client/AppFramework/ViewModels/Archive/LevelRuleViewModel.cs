using AppFramework.Core.Config.Model;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 分级规则行 VM：转发 <see cref="LevelRule"/> 字段，
    /// 判定范围即时格式校验，颜色提供预设色板与色块画刷。
    /// </summary>
    public class LevelRuleViewModel : ViewModelBase
    {
        private readonly GraphNodeViewModel _owner;

        /// <summary>分级规则定义（档案副本内对象引用）</summary>
        public LevelRule Rule { get; }

        /// <summary>等级颜色下拉选项（命名色板 + 当前自定义色合成项 + 「自定义...」，随色板版本/当前值重建）。</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _colorOptions;
        private int _colorOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> ColorOptions
        {
            get
            {
                if (_colorOptions is null || _colorOptionsVersion != ColorPaletteManager.Version)
                {
                    _colorOptions = ColorPaletteManager.BuildOptions(null, Rule.Color);
                    _colorOptionsVersion = ColorPaletteManager.Version;
                }

                return _colorOptions;
            }
        }

        /// <summary>背景色下拉选项（首项空=未设置 + 命名色板 + 「自定义...」，随色板版本/当前值重建）。</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _bgOptions;
        private int _bgOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> BackgroundColorOptions
        {
            get
            {
                if (_bgOptions is null || _bgOptionsVersion != ColorPaletteManager.Version)
                {
                    _bgOptions = ColorPaletteManager.BuildOptions(LanguageManager.Instance["ARC_LevelBgNotSet"], Rule.BackgroundColor);
                    _bgOptionsVersion = ColorPaletteManager.Version;
                }

                return _bgOptions;
            }
        }

        private string _judgeRangeError = string.Empty;
        /// <summary>判定范围格式错误（空串表示无错误）</summary>
        public string JudgeRangeError
        {
            get => _judgeRangeError;
            private set
            {
                if (_judgeRangeError != value)
                {
                    _judgeRangeError = value;
                    this.RaisePropertyChanged(nameof(JudgeRangeError));
                    this.RaisePropertyChanged(nameof(HasJudgeRangeError));
                }
            }
        }

        /// <summary>判定范围存在格式错误</summary>
        public bool HasJudgeRangeError => _judgeRangeError.Length > 0;

        /// <summary>本行判定范围的合法段摘要（输入框下方 chips）</summary>
        public IReadOnlyList<string> JudgeRangeSegments => RangeSummary.Of(Rule.JudgeRange);

        /// <summary>存在可展示的范围段摘要</summary>
        public bool HasJudgeRangeSummary => JudgeRangeSegments.Count > 0;

        /// <summary>打开范围可视化编辑器命令（表格 + 数值轴预览）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenRangeEditorCommand { get; }

        /// <summary>等级名称</summary>
        public string LevelName
        {
            get => Rule.LevelName;
            set
            {
                value ??= string.Empty;
                if (Rule.LevelName == value)
                {
                    return;
                }
                Rule.LevelName = value;
                this.RaisePropertyChanged(nameof(LevelName));
                _owner.NotifyDirty();
            }
        }

        /// <summary>该等级的判定范围字符串（即时格式校验）</summary>
        public string JudgeRange
        {
            get => Rule.JudgeRange;
            set
            {
                value ??= string.Empty;
                if (Rule.JudgeRange == value)
                {
                    return;
                }
                Rule.JudgeRange = value;
                this.RaisePropertyChanged(nameof(JudgeRange));
                this.RaisePropertyChanged(nameof(JudgeRangeSegments));
                this.RaisePropertyChanged(nameof(HasJudgeRangeSummary));
                JudgeRangeError = GraphNodeViewModel.IsRangeTextValid(value)
                    ? string.Empty
                    : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
                _owner.NotifyDirty();
            }
        }

        /// <summary>等级显示颜色（"#RRGGBB"）</summary>
        public string Color
        {
            get => Rule.Color;
            set
            {
                string? resolved = ColorPaletteManager.ResolveSelection(value, Rule.Color);
                if (resolved is null)
                {
                    // 自定义取消：回推原值让下拉复位
                    this.RaisePropertyChanged(nameof(Color));
                    return;
                }

                resolved = ColorEntry.Normalize(resolved);
                if (Rule.Color == resolved)
                {
                    return;
                }
                Rule.Color = resolved;
                _colorOptions = null;
                this.RaisePropertyChanged(nameof(Color));
                this.RaisePropertyChanged(nameof(ColorBrush));
                this.RaisePropertyChanged(nameof(ColorOptions));
                _owner.NotifyDirty();
            }
        }

        /// <summary>色块显示画刷（非法颜色串回退黑色）</summary>
        public System.Windows.Media.Brush ColorBrush => CreateBrush(Rule.Color);

        /// <summary>等级背景显示颜色（"#RRGGBB"；空=未设置）</summary>
        public string BackgroundColor
        {
            get => Rule.BackgroundColor;
            set
            {
                string? resolved = ColorPaletteManager.ResolveSelection(value, Rule.BackgroundColor);
                if (resolved is null)
                {
                    this.RaisePropertyChanged(nameof(BackgroundColor));
                    return;
                }

                resolved = ColorEntry.Normalize(resolved);
                if (Rule.BackgroundColor == resolved)
                {
                    return;
                }
                Rule.BackgroundColor = resolved;
                _bgOptions = null;
                this.RaisePropertyChanged(nameof(BackgroundColor));
                this.RaisePropertyChanged(nameof(BackgroundColorBrush));
                this.RaisePropertyChanged(nameof(BackgroundColorOptions));
                _owner.NotifyDirty();
            }
        }

        /// <summary>背景色块预览画刷（未设置=透明，非法串回退黑色）</summary>
        public System.Windows.Media.Brush BackgroundColorBrush =>
            string.IsNullOrEmpty(Rule.BackgroundColor)
                ? System.Windows.Media.Brushes.Transparent
                : CreateBrush(Rule.BackgroundColor);

        /// <summary>
        /// 创建分级规则行 VM。
        /// </summary>
        public LevelRuleViewModel(GraphNodeViewModel owner, LevelRule rule)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            Rule = rule ?? throw new ArgumentNullException(nameof(rule));
            JudgeRangeError = GraphNodeViewModel.IsRangeTextValid(rule.JudgeRange)
                ? string.Empty
                : LanguageManager.Instance["ARC_JudgeRangeInvalid"];
            OpenRangeEditorCommand = ReactiveCommand.Create(OpenRangeEditor);
        }

        /// <summary>打开范围可视化编辑器（确定后走 JudgeRange setter，校验与脏标记链与原样一致）</summary>
        private void OpenRangeEditor()
        {
            string? edited = RangeEditorLauncher.Edit(JudgeRange);
            if (edited is not null)
            {
                JudgeRange = edited;
            }
        }

        private static System.Windows.Media.Brush CreateBrush(string color)
        {
            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(color) is System.Windows.Media.Color mediaColor)
                {
                    System.Windows.Media.SolidColorBrush brush = new(mediaColor);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 非法颜色串回退黑色
            }
            return System.Windows.Media.Brushes.Black;
        }
    }
}

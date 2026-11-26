using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;
// 项目同时引用了 WinForms：其 HorizontalAlignment 与 WPF 的同名枚举冲突，刻度对齐一律取 WPF 版本
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 范围算子下拉选项（区间开闭的可视化表达：大于/大于等于/小于/小于等于）。
    /// </summary>
    public sealed class RangeOperatorOption
    {
        /// <summary>是否为闭区间端点（true = 含等号，对应 "[" / "]"）</summary>
        public required bool IsInclusive { get; init; }

        /// <summary>本地化显示文本</summary>
        public required string Display { get; init; }
    }

    /// <summary>
    /// 数值轴刻度：文本 + 锁定位置（0~1 比例）+ 对齐偏好，由 <see cref="ProportionalPanel"/> 按面板宽度绝对定位。
    /// 条形与刻度共用同一份 axisMin/axisSpan 归一化、又落在同一像素宽度内，
    /// 所以数字能直接指到条上对应端点（旧的「轴带左/中/右三格」写法做不到：那是外扩后的轴端而非用户输入值）。
    /// </summary>
    public sealed class RangeAxisTick
    {
        /// <summary>刻度文本（用户真实输入的端点值）</summary>
        public required string Text { get; init; }

        /// <summary>刻度锚点在预览区宽度上的相对位置（= (端点值 - axisMin) / axisSpan，与条形同一归一化）</summary>
        public required double Ratio { get; init; }

        /// <summary>文本对齐：靠轴两端时改为贴边，免得溢出到预览区外</summary>
        public required HorizontalAlignment Alignment { get; init; }
    }

    /// <summary>
    /// 范围编辑表格的一行 = 一个区间段（老程序 EditRangeView 的算子 + 数值 + 删除行结构）。
    /// 任一字段变化都会通知宿主 <see cref="RangeEditorViewModel"/> 重算结果串与数值轴预览。
    /// </summary>
    public class RangeRowViewModel : ViewModelBase
    {
        // 算子候选按当前语言缓存：静态字段会被首个开窗语言钉死，切语言后重开窗口需拿到新译文
        // （窗口为模态且短生命周期，不存在"开着窗口时切语言"的进行中行引用失效问题）
        private static string? _optionsCulture;
        private static IReadOnlyList<RangeOperatorOption>? _lowerOptions;
        private static IReadOnlyList<RangeOperatorOption>? _upperOptions;

        /// <summary>下界算子候选（大于等于 = 闭、大于 = 开）</summary>
        public static IReadOnlyList<RangeOperatorOption> LowerOperatorOptions
        {
            get
            {
                EnsureOptions();
                return _lowerOptions!;
            }
        }

        /// <summary>上界算子候选（小于等于 = 闭、小于 = 开）</summary>
        public static IReadOnlyList<RangeOperatorOption> UpperOperatorOptions
        {
            get
            {
                EnsureOptions();
                return _upperOptions!;
            }
        }

        private static void EnsureOptions()
        {
            string culture = LanguageManager.CurrentCulture.Name;
            if (string.Equals(_optionsCulture, culture, StringComparison.Ordinal) && _lowerOptions is not null && _upperOptions is not null)
            {
                return;
            }

            _optionsCulture = culture;
            _lowerOptions =
            [
                new RangeOperatorOption { IsInclusive = true, Display = LanguageManager.Instance["ARC_RangeGe"] },
                new RangeOperatorOption { IsInclusive = false, Display = LanguageManager.Instance["ARC_RangeGt"] }
            ];
            _upperOptions =
            [
                new RangeOperatorOption { IsInclusive = true, Display = LanguageManager.Instance["ARC_RangeLe"] },
                new RangeOperatorOption { IsInclusive = false, Display = LanguageManager.Instance["ARC_RangeLt"] }
            ];
        }

        private readonly Action<RangeRowViewModel> _remove;

        private RangeOperatorOption _lowerOperator = LowerOperatorOptions[0];
        private RangeOperatorOption _upperOperator = UpperOperatorOptions[0];
        private double _lowerValue;
        private double _upperValue;
        // 预览条改用「星型比例三列」定位（左空隙 | 条体 | 右空隙），与刻度共用同一套归一化，
        // 因此条上端点与下方数字处在同一像素坐标系里
        private double _barLeftRatio;
        private double _barWidthRatio;
        private double _barRightRatio;

        /// <summary>下界算子（决定 "[" 或 "("）</summary>
        public RangeOperatorOption LowerOperator
        {
            get => _lowerOperator;
            set
            {
                if (ReferenceEquals(_lowerOperator, value))
                {
                    return;
                }
                _lowerOperator = value;
                this.RaisePropertyChanged(nameof(LowerOperator));
                this.RaisePropertyChanged(nameof(LowInclusive));
                this.RaisePropertyChanged(nameof(SegmentText));
                this.RaisePropertyChanged(nameof(LowerHollowVisible));
                NotifyRowChanged();
            }
        }

        /// <summary>上界算子（决定 "]" 或 ")"）</summary>
        public RangeOperatorOption UpperOperator
        {
            get => _upperOperator;
            set
            {
                if (ReferenceEquals(_upperOperator, value))
                {
                    return;
                }
                _upperOperator = value;
                this.RaisePropertyChanged(nameof(UpperOperator));
                this.RaisePropertyChanged(nameof(HighInclusive));
                this.RaisePropertyChanged(nameof(SegmentText));
                this.RaisePropertyChanged(nameof(UpperHollowVisible));
                NotifyRowChanged();
            }
        }

        /// <summary>下界数值</summary>
        public double LowerValue
        {
            get => _lowerValue;
            set
            {
                if (_lowerValue == value)
                {
                    return;
                }
                _lowerValue = value;
                this.RaisePropertyChanged(nameof(LowerValue));
                this.RaisePropertyChanged(nameof(SegmentText));
                this.RaisePropertyChanged(nameof(IsInverted));
                NotifyRowChanged();
            }
        }

        /// <summary>上界数值</summary>
        public double UpperValue
        {
            get => _upperValue;
            set
            {
                if (_upperValue == value)
                {
                    return;
                }
                _upperValue = value;
                this.RaisePropertyChanged(nameof(UpperValue));
                this.RaisePropertyChanged(nameof(SegmentText));
                this.RaisePropertyChanged(nameof(IsInverted));
                NotifyRowChanged();
            }
        }

        /// <summary>下界是否闭区间</summary>
        public bool LowInclusive => _lowerOperator.IsInclusive;

        /// <summary>上界是否闭区间</summary>
        public bool HighInclusive => _upperOperator.IsInclusive;

        /// <summary>下界开区间标记（预览条左端画空心块）</summary>
        public bool LowerHollowVisible => !LowInclusive;

        /// <summary>上界开区间标记（预览条右端画空心块）</summary>
        public bool UpperHollowVisible => !HighInclusive;

        /// <summary>上下界颠倒（上界小于下界：结果串仍可保存，运行时按"永不命中"处理，此处仅提示）</summary>
        public bool IsInverted => _upperValue < _lowerValue;

        /// <summary>数值轴预览：本段条形左侧的空白权重（Star，= 下界在轴带中的归一化位置）</summary>
        public GridLength BarLeftSpace => new(_barLeftRatio, GridUnitType.Star);

        /// <summary>数值轴预览：条形本体的宽度权重（Star）</summary>
        public GridLength BarSpace => new(_barWidthRatio, GridUnitType.Star);

        /// <summary>数值轴预览：本段条形右侧的空白权重（Star）</summary>
        public GridLength BarRightSpace => new(_barRightRatio, GridUnitType.Star);

        /// <summary>本段规范串（"[0,5]" 形态，工具提示与结果串共用一份算法）</summary>
        public string SegmentText => RangeEditorViewModel.FormatSegment(ToSegment());

        /// <summary>删除本行命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> RemoveCommand { get; }

        /// <summary>
        /// 创建范围行（初始值直接赋字段，不触发宿主重算）
        /// </summary>
        public RangeRowViewModel(Action<RangeRowViewModel> remove, double low = 0, double high = 0,
            bool lowInclusive = true, bool highInclusive = true)
        {
            _remove = remove ?? throw new ArgumentNullException(nameof(remove));
            _lowerValue = low;
            _upperValue = high;
            _lowerOperator = lowInclusive ? LowerOperatorOptions[0] : LowerOperatorOptions[1];
            _upperOperator = highInclusive ? UpperOperatorOptions[0] : UpperOperatorOptions[1];
            RemoveCommand = ReactiveCommand.Create(() => _remove(this));
        }

        /// <summary>转成运行时范围段（与工具侧 RangeCollection 解析结果同构）</summary>
        public RangeSegment ToSegment() => new()
        {
            Low = _lowerValue,
            High = _upperValue,
            LowInclusive = LowInclusive,
            HighInclusive = HighInclusive
        };

        /// <summary>
        /// 宿主重算轴带后写回预览比例（条体左端 = 下界位置、宽度 = 段长占轴带比例，
        /// 与刻度用的是同一个 axisMin/axisSpan，端点不再靠内缩像素区分开闭，而由空心块表达）
        /// </summary>
        internal void ApplyAxis(double axisMin, double axisSpan)
        {
            double leftRatio;
            double widthRatio;
            if (axisSpan > 0)
            {
                leftRatio = Math.Clamp((_lowerValue - axisMin) / axisSpan, 0d, 1d);
                // 上下界颠倒时段宽为负，收成 0 由 MinWidth 保底显示成一条细线
                widthRatio = Math.Clamp((_upperValue - _lowerValue) / axisSpan, 0d, 1d - leftRatio);
            }
            else
            {
                leftRatio = 0;
                widthRatio = 0;
            }
            double rightRatio = Math.Max(0d, 1d - leftRatio - widthRatio);

            bool changed = Math.Abs(_barLeftRatio - leftRatio) > 0.0001
                || Math.Abs(_barWidthRatio - widthRatio) > 0.0001
                || Math.Abs(_barRightRatio - rightRatio) > 0.0001;
            _barLeftRatio = leftRatio;
            _barWidthRatio = widthRatio;
            _barRightRatio = rightRatio;
            if (changed)
            {
                this.RaisePropertyChanged(nameof(BarLeftSpace));
                this.RaisePropertyChanged(nameof(BarSpace));
                this.RaisePropertyChanged(nameof(BarRightSpace));
            }
        }

        /// <summary>轴带无法换算时（无有效段）把本段推到最右侧零宽，避免残留上一次的预览位置</summary>
        internal void ClearAxis()
        {
            if (_barLeftRatio != 0 || _barWidthRatio != 0)
            {
                _barLeftRatio = 0;
                _barWidthRatio = 0;
                _barRightRatio = 1;
                this.RaisePropertyChanged(nameof(BarLeftSpace));
                this.RaisePropertyChanged(nameof(BarSpace));
                this.RaisePropertyChanged(nameof(BarRightSpace));
            }
        }

        private void NotifyRowChanged() => RowChanged?.Invoke(this);

        /// <summary>行内任一字段变化（宿主据此重算结果串与轴带）</summary>
        internal event Action<RangeRowViewModel>? RowChanged;
    }

    /// <summary>
    /// 范围可视化编辑器 ViewModel：表格行 ↔ 范围串（"[低,高];…"）双向转换。
    /// 数据契约不变——产出串与 <see cref="RangeCollection"/> 解析/序列化格式一致，
    /// 因此运行时工具、GraphValidator、档案序列化全部无需改动。
    /// </summary>
    public class RangeEditorViewModel : ViewModelBase
    {
        /// <summary>范围行集合（一行 = 一个区间段）</summary>
        public ObservableCollection<RangeRowViewModel> Rows { get; } = [];

        /// <summary>编辑结果串（表格内容的规范序列化，直接回填范围输入框）</summary>
        public string ResultText { get; private set; } = string.Empty;

        /// <summary>是否点了确定（启动器据此决定回写还是放弃）</summary>
        public bool Confirmed { get; private set; }

        /// <summary>关闭窗口回调（由 View 赋值）</summary>
        public Action? CloseAction { get; set; }

        private string _unparsedNotice = string.Empty;
        /// <summary>原串存在无法解析段时的提示（RangeCollection.Parse 会静默丢段，这里显式告知）</summary>
        public string UnparsedNotice
        {
            get => _unparsedNotice;
            private set
            {
                this.RaiseAndSetIfChanged(ref _unparsedNotice, value);
                this.RaisePropertyChanged(nameof(HasUnparsedNotice));
            }
        }

        /// <summary>存在丢段提示</summary>
        public bool HasUnparsedNotice => _unparsedNotice.Length > 0;

        private bool _hasPreview;
        /// <summary>是否有可画的区间（无段或轴带为零时隐藏预览）</summary>
        public bool HasPreview
        {
            get => _hasPreview;
            private set
            {
                this.RaiseAndSetIfChanged(ref _hasPreview, value);
                this.RaisePropertyChanged(nameof(PreviewVisibility));
            }
        }

        /// <summary>预览区可见性（供 Visibility 直接绑定，省一个转换器）</summary>
        public Visibility PreviewVisibility => HasPreview ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>数值轴刻度（用户输入端点的去重集合，与条形共用比例坐标；集合内容每次 Recompute 重建）</summary>
        public ObservableCollection<RangeAxisTick> AxisTicks { get; } = [];

        private string _resultDisplay = string.Empty;
        /// <summary>结果串只读展示（与 ResultText 同步，绑定用）</summary>
        public string ResultDisplay
        {
            get => _resultDisplay;
            private set => this.RaiseAndSetIfChanged(ref _resultDisplay, value);
        }

        /// <summary>添加区间行</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddRowCommand { get; }

        /// <summary>确定（写 Confirmed 后关窗）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OkCommand { get; }

        /// <summary>取消（不改 Confirmed，启动器不回写）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

        /// <summary>复制结果串到剪贴板</summary>
        public ReactiveCommand<RxVoid, RxVoid> CopyCommand { get; }

        /// <summary>从剪贴板粘贴范围串并重建表格</summary>
        public ReactiveCommand<RxVoid, RxVoid> PasteCommand { get; }

        /// <summary>
        /// 创建范围编辑器（rangeText 为范围输入框当前串；空串给一行默认闭区间待填）
        /// </summary>
        public RangeEditorViewModel(string? rangeText)
        {
            AddRowCommand = ReactiveCommand.Create(AddRow);
            OkCommand = ReactiveCommand.Create(Confirm);
            CancelCommand = ReactiveCommand.Create(() => CloseAction?.Invoke());
            CopyCommand = ReactiveCommand.Create(CopyToClipboard);
            PasteCommand = ReactiveCommand.Create(PasteFromClipboard);

            LoadFrom(rangeText);
            Recompute();
        }

        /// <summary>按现有范围串重建表格（粘贴与构造共用）</summary>
        public void LoadFrom(string? rangeText)
        {
            foreach (RangeRowViewModel row in Rows)
            {
                Detach(row);
            }
            Rows.Clear();

            string source = (rangeText ?? string.Empty).Trim();
            int declaredSegments = source.Length == 0
                ? 0
                : source.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

            RangeCollection parsed = RangeCollection.Parse(source);
            foreach (RangeSegment segment in parsed.Segments)
            {
                AddSegment(segment);
            }

            if (Rows.Count == 0)
            {
                AddRow();
            }

            // 解析器宽容丢段：明示告知，避免"确定"后用户以为原数据还在
            UnparsedNotice = declaredSegments > parsed.Segments.Count
                ? string.Format(LanguageManager.Instance["ARC_RangeDeletedUnparsed"], declaredSegments - parsed.Segments.Count)
                : string.Empty;
        }

        /// <summary>单个范围段 → 规范串（不变文化格式化，与 RangeCollection 的 InvariantCulture 解析对齐）</summary>
        public static string FormatSegment(RangeSegment segment)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"{(segment.LowInclusive ? '[' : '(')}{segment.Low},{segment.High}{(segment.HighInclusive ? ']' : ')')}");
        }

        #region 命令实现

        private void AddRow()
        {
            RangeRowViewModel row = new(RemoveRow);
            AddSegment(row);
            Recompute();
        }

        private void RemoveRow(RangeRowViewModel row)
        {
            if (row is null || !Rows.Remove(row))
            {
                return;
            }
            Detach(row);
            Recompute();
        }

        private void Confirm()
        {
            Confirmed = true;
            CloseAction?.Invoke();
        }

        private void CopyToClipboard()
        {
            try
            {
                System.Windows.Clipboard.SetText(ResultText);
            }
            catch (Exception ex)
            {
                // 剪贴板被占用（另一进程持有）时不影响编辑，只记日志
                AppLogger.Error($"RangeEditor copy failed: {ex.Message}", ex, category: LogCategory.UserAction);
            }
        }

        private void PasteFromClipboard()
        {
            try
            {
                string text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                // 与输入框同一套清洗，避免粘进中文括号导致整段解析不出来
                LoadFrom(AsciiInput.Sanitize(text, AsciiInput.RangeStripPattern));
                Recompute();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"RangeEditor paste failed: {ex.Message}", ex, category: LogCategory.UserAction);
            }
        }

        #endregion

        #region 私有

        private void AddSegment(RangeSegment segment)
        {
            AddSegment(new RangeRowViewModel(RemoveRow, segment.Low, segment.High,
                segment.LowInclusive, segment.HighInclusive));
        }

        private void AddSegment(RangeRowViewModel row)
        {
            row.RowChanged += OnRowChanged;
            Rows.Add(row);
        }

        private void Detach(RangeRowViewModel row) => row.RowChanged -= OnRowChanged;

        private void OnRowChanged(RangeRowViewModel row) => Recompute();

        /// <summary>重算结果串与数值轴预览（轴带 = 全体端点 min..max 外扩 5%）</summary>
        private void Recompute()
        {
            List<string> parts = new(Rows.Count);
            double min = double.MaxValue;
            double max = double.MinValue;
            foreach (RangeRowViewModel row in Rows)
            {
                parts.Add(FormatSegment(row.ToSegment()));
                min = Math.Min(min, Math.Min(row.LowerValue, row.UpperValue));
                max = Math.Max(max, Math.Max(row.LowerValue, row.UpperValue));
            }

            ResultText = string.Join(";", parts);
            this.RaisePropertyChanged(nameof(ResultText));
            ResultDisplay = ResultText;

            bool valid = Rows.Count > 0 && max > min;
            HasPreview = valid;
            if (!valid)
            {
                foreach (RangeRowViewModel row in Rows)
                {
                    row.ClearAxis();
                }
                AxisTicks.Clear();
                return;
            }

            double padding = Math.Max((max - min) * 0.05, 1e-6);
            double axisMin = min - padding;
            double axisSpan = (max - min) + padding * 2;
            foreach (RangeRowViewModel row in Rows)
            {
                row.ApplyAxis(axisMin, axisSpan);
            }

            BuildTicks(axisMin, axisSpan);
        }

        /// <summary>
        /// 以用户输入的端点为刻度：升序 → 相邻过近（轴带 0.5%）合并→ 多于 8 个时只留全体最小/最大，
        /// 避免密集段下数字互相重叠到不可读。
        /// </summary>
        private void BuildTicks(double axisMin, double axisSpan)
        {
            AxisTicks.Clear();

            List<double> endpoints = new(Rows.Count * 2);
            foreach (RangeRowViewModel row in Rows)
            {
                endpoints.Add(row.LowerValue);
                endpoints.Add(row.UpperValue);
            }
            endpoints.Sort();

            double mergeGap = axisSpan * 0.005;
            List<double> picked = new();
            foreach (double value in endpoints)
            {
                if (picked.Count > 0 && value - picked[^1] < mergeGap)
                {
                    continue;
                }
                picked.Add(value);
            }
            if (picked.Count > 8)
            {
                picked = [picked[0], picked[^1]];
            }

            foreach (double value in picked)
            {
                double ratio = Math.Clamp((value - axisMin) / axisSpan, 0d, 1d);
                AxisTicks.Add(new RangeAxisTick
                {
                    Text = FormatTick(value),
                    Ratio = ratio,
                    Alignment = ratio < 0.08 ? HorizontalAlignment.Left
                        : ratio > 0.92 ? HorizontalAlignment.Right
                        : HorizontalAlignment.Center
                });
            }
        }

        /// <summary>刻度文本：保留用户输入精度（5 就写 5，不是 5.000），固定区域文化避免小数点符号抖动</summary>
        private static string FormatTick(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

        #endregion
    }
}

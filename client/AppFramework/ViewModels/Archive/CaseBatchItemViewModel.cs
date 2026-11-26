using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Service.Persistence.Cases;
using ReactiveUI;
using ReactiveUI.Primitives;
using Brush = System.Windows.Media.Brush;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 批量导出结果行：一条明细（= 一个按序列号的运行目录）的处理结果。
    /// <para>
    /// 只承载展示：状态文案/色块走 resx + 主题画刷，错误与警告分开（警告不改状态，
    /// 例如图像渲染失败但测试数据已写盘）。行内「打开目录」只在该条产出目录存在时可用。
    /// </para>
    /// </summary>
    public sealed class CaseBatchItemViewModel : ViewModelBase
    {
        /// <summary>记录时间展示格式（与被导入数据的汇总 CSV 同口径，秒级足够）</summary>
        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

        private readonly CaseBatchItemResult _result;

        /// <summary>
        /// 按一条执行结果建行。
        /// </summary>
        /// <param name="result">编排器给出的单条结果</param>
        /// <param name="openFolder">打开该条产出目录的回调（null = 行内不提供打开操作）</param>
        public CaseBatchItemViewModel(CaseBatchItemResult result, Action<CaseBatchItemResult>? openFolder = null)
        {
            _result = result ?? throw new ArgumentNullException(nameof(result));
            OpenFolderCommand = ReactiveCommand.Create(
                () => openFolder?.Invoke(_result),
                this.WhenAnyValue(x => x.CanOpenFolder));
        }

        /// <summary>底层结果（宿主据此做后续动作，如定位失败条目）</summary>
        public CaseBatchItemResult Result => _result;

        /// <summary>产品序列号（取自被导入数据）</summary>
        public string SerialNumber => _result.SerialNumber;

        /// <summary>记录时间文案（取自被导入数据）</summary>
        public string RecordTimeText =>
            _result.RecordTime.ToString(TimeFormat, CultureInfo.CurrentCulture);

        /// <summary>处理状态</summary>
        public CaseBatchItemStatus Status => _result.Status;

        /// <summary>状态文案（成功/跳过/失败/取消）</summary>
        public string StatusText => LanguageManager.Instance[_result.Status switch
        {
            CaseBatchItemStatus.Succeeded => "PRV_BatchStatusSucceeded",
            CaseBatchItemStatus.Skipped => "PRV_BatchStatusSkipped",
            CaseBatchItemStatus.Failed => "PRV_BatchStatusFailed",
            _ => "PRV_BatchStatusCancelled",
        }];

        /// <summary>状态色块（成功绿/跳过橙/失败红/取消灰，与主题同一套色板）</summary>
        public Brush StatusBrush => PreviewTestItemState.ThemeBrush(_result.Status switch
        {
            CaseBatchItemStatus.Succeeded => "DarkSuccessBrush",
            CaseBatchItemStatus.Skipped => "DarkWarningBrush",
            CaseBatchItemStatus.Failed => "DangerBrush",
            _ => "SecondaryTextBrush",
        });

        /// <summary>产出目录（成功时有值；空 = 未写盘）</summary>
        public string OutputDirectory => _result.OutputDirectory ?? string.Empty;

        /// <summary>失败/跳过原因（已本地化文案；空 = 无错误）</summary>
        public string ErrorText => _result.Error ?? string.Empty;

        /// <summary>有错误/跳过原因</summary>
        public bool HasError => ErrorText.Length > 0;

        /// <summary>非致命警告（图像渲染失败等；与错误分开显示，不影响状态）</summary>
        public string WarningText => _result.Warnings is { Count: > 0 } warnings
            ? string.Join(Environment.NewLine, warnings)
            : string.Empty;

        /// <summary>有非致命警告</summary>
        public bool HasWarnings => WarningText.Length > 0;

        /// <summary>
        /// 有产出目录路径（决定行内「打开」按钮可用）。
        /// <para>
        /// 只判路径非空，不探测目录是否真实存在：<c>Directory.Exists</c> 是瞬时值且只在构造时求值一次，
        /// 目录若稍后才建出来，按钮就一直隐藏/禁用。真实存在性由点击时兼容（见打开回调）。
        /// </para>
        /// </summary>
        public bool CanOpenFolder => OutputDirectory.Length > 0;

        /// <summary>打开本条的产出目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenFolderCommand { get; }
    }
}

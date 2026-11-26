// ============================================================================
//  文件：HipotCardViewModel.cs
//  说明：绝缘耐压测试主页的单张结果信息卡片 ViewModel。
//        每张卡片对应仪表一步测试（直流耐压 / 绝缘电阻），显示：
//        - 实测电压（kV，测试项内 XValue 通道）
//        - 主值（泄漏电流 mA / 绝缘电阻 GΩ，判定值）
//        - 单项 OK/NG 状态（测试中/待机为本地化文本）
//        数据来源 = 上下文当前 GraphExecutionResult 的 2 个测试项
//        （与持久化/上传同源，单位换算已在结果合成器单点完成——所见即所存）。
//        测试中实时刷新：ApplyLiveStep 消费 FETCh? 状态帧步骤值（换算与合成同源），
//        仅更新数值文本，判定/状态仍由完成路径 ApplyResult 终写。
// ============================================================================

using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.HipotTest.Models;
using ReactiveUI;

namespace AppFramework.Module.HipotTest.UI.ViewModels
{
    /// <summary>
    /// 结果信息卡片：一张卡片 = 仪表一步测试的电压值与判定主值。
    /// 由主页 VM 持有一组（直流耐压 / 绝缘电阻），经隐式模板渲染。
    /// </summary>
    public sealed class HipotCardViewModel : ViewModelBase
    {
        private readonly string _titleKey;
        private readonly string _primaryLabelKey;
        private readonly string _itemName;
        private readonly string _primaryUnit;
        private readonly Func<double, double> _liveConverter;

        private string _voltageText = "-";
        private string _primaryValueText = "-";
        private bool? _isOk;
        private bool _isTesting;

        /// <param name="titleKey">卡片标题语言资源键（HIP_CardDcTitle / HIP_CardIrTitle）</param>
        /// <param name="primaryLabelKey">主值标签语言资源键（HIP_CardLeakageCurrent / HIP_CardResistance）</param>
        /// <param name="itemName">测试项名（结果合成器常量：直流耐压 / 绝缘电阻）</param>
        /// <param name="primaryUnit">主值单位（mA / GΩ，协议换算后单位）</param>
        /// <param name="liveConverter">测试中实时主值换算（协议基单位 → 展示单位，与结果合成器同源）</param>
        public HipotCardViewModel(
            string titleKey,
            string primaryLabelKey,
            string itemName,
            string primaryUnit,
            Func<double, double> liveConverter)
        {
            _titleKey = titleKey;
            _primaryLabelKey = primaryLabelKey;
            _itemName = itemName;
            _primaryUnit = primaryUnit;
            _liveConverter = liveConverter;
        }

        /// <summary>卡片标题（本地化）</summary>
        public string Title => LanguageManager.Instance[_titleKey];

        /// <summary>主值字段标签（本地化）</summary>
        public string PrimaryLabel => LanguageManager.Instance[_primaryLabelKey];

        /// <summary>实测电压文本（"4.382 kV"；无值为 "-"）</summary>
        public string VoltageText
        {
            get => _voltageText;
            private set => this.RaiseAndSetIfChanged(ref _voltageText, value);
        }

        /// <summary>主值文本（"0.002 mA" / "148.6 GΩ"；无值为 "-"）</summary>
        public string PrimaryValueText
        {
            get => _primaryValueText;
            private set => this.RaiseAndSetIfChanged(ref _primaryValueText, value);
        }

        /// <summary>单项判定（null=未测试；视图据此前景色 OK 绿/NG 红）</summary>
        public bool? IsOk
        {
            get => _isOk;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isOk, value);
                this.RaisePropertyChanged(nameof(StatusText));
            }
        }

        /// <summary>是否处于测试中（视图据此判显"测试中"并着色）</summary>
        public bool IsTesting
        {
            get => _isTesting;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isTesting, value);
                this.RaisePropertyChanged(nameof(StatusText));
            }
        }

        /// <summary>
        /// 状态文本：测试中 → 本地化"测试中"；有判定 → OK/NG（恒显常量，与语言设置无关）；
        /// 无判定 → 本地化"待机"。
        /// </summary>
        public string StatusText => IsTesting
            ? LanguageManager.Instance["HIP_CardStatusTesting"]
            : IsOk switch
            {
                true => "OK",
                false => "NG",
                _ => LanguageManager.Instance["HIP_CardStatusIdle"],
            };

        /// <summary>复位为待机显示（待机/未开始；新一轮尚未触发时的初始态）</summary>
        public void ResetToIdle()
        {
            VoltageText = "-";
            PrimaryValueText = "-";
            IsOk = null;
            IsTesting = false;
        }

        /// <summary>置为"测试中"（进入测试阶段：值清空、判定复位）</summary>
        public void SetTesting()
        {
            VoltageText = "-";
            PrimaryValueText = "-";
            IsOk = null;
            IsTesting = true;
        }

        /// <summary>
        /// 测试被中断回退待机（Testing → Wait 前置失败路径）：仅当仍显示"测试中"时
        /// 恢复待机；已完成结果驻留（Completed 路径）与待机不动。
        /// </summary>
        public void RecoverFromInterruptedTest()
        {
            if (IsTesting)
            {
                ResetToIdle();
            }
        }

        /// <summary>
        /// 按本轮合成结果刷新（Completed 路径）：取本步骤测试项（按结果合成器的稳定测试项名
        /// 匹配）——电压读 XValue、主值读 Value；项缺失或未终（缺步/占位兜底）按 NG 显示
        /// （安全方向，与合成器判定一致）。
        /// </summary>
        public void ApplyResult(GraphExecutionResult result)
        {
            ArgumentNullException.ThrowIfNull(result);

            TestItemResult? item = Find(result, _itemName);

            VoltageText = item?.XValue is double voltageValue
                ? $"{FormatValue(voltageValue)} kV"
                : "-";
            PrimaryValueText = item?.Value is double primaryValue
                ? $"{FormatValue(primaryValue)} {_primaryUnit}"
                : "-";
            IsTesting = false;
            IsOk = item is not null && item.IsSuccess && item.IsOk;
        }

        /// <summary>
        /// 测试中实时刷新（FETCh? 状态帧/自动返回帧的步骤值）：仅更新数值文本，不动判定与
        /// "测试中"状态（终态仍由 ApplyResult 统一写入）；占位字段（null，"-----" 未完成）
        /// 保持当前显示不清空。
        /// </summary>
        public void ApplyLiveStep(HipotStepResult step)
        {
            ArgumentNullException.ThrowIfNull(step);

            if (step.VoltageKv is double voltageValue)
            {
                VoltageText = $"{FormatValue(voltageValue)} kV";
            }

            if (step.MeasuredValue is double measured)
            {
                PrimaryValueText = $"{FormatValue(_liveConverter(measured))} {_primaryUnit}";
            }
        }

        /// <summary>语言切换时刷新本地化文本（标题/标签/状态）</summary>
        public void RefreshTexts()
        {
            this.RaisePropertyChanged(nameof(Title));
            this.RaisePropertyChanged(nameof(PrimaryLabel));
            this.RaisePropertyChanged(nameof(StatusText));
        }

        private static TestItemResult? Find(GraphExecutionResult result, string itemName)
        {
            foreach (TestItemResult item in result.ItemResults)
            {
                if (string.Equals(item.ItemName, itemName, StringComparison.Ordinal))
                {
                    return item;
                }
            }

            return null;
        }

        /// <summary>通用数值格式化（6 位有效数字：覆盖 4.382 kV / 0.002 mA / 148.6 GΩ 量级）</summary>
        private static string FormatValue(double value)
            => value.ToString("G6", CultureInfo.InvariantCulture);
    }
}

// ============================================================================
//  文件：ServoPressLiveStepRowViewModel.cs
//  说明：主页步序列表行（静态步序参数 + 该步实时采样）。
//        静态列取自档案步序供人工点检（压接位置/压力上下限/保压时间）；
//        实测列取自采样器的逐步切片（该步最大压力），判定按该步档案上下限实时复核。
// ============================================================================

using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using ReactiveUI;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>步序列表行：档案定义（目标）+ 实时采样（实测）+ 实时判定。</summary>
    public sealed class ServoPressLiveStepRowViewModel : ViewModelBase
    {
        private readonly ServoPressStep _step;
        private string _maxPressureText = "—";
        private bool? _isOk;
        private bool _isActive;

        /// <param name="step">档案步序定义</param>
        /// <param name="unitConverter">压力显示单位换算器（内部 kg）</param>
        public ServoPressLiveStepRowViewModel(ServoPressStep step, ServoPressUnitConverter unitConverter)
        {
            _step = step ?? throw new ArgumentNullException(nameof(step));
            _ = unitConverter; // 单位统一由 ServoPressUnitContext 提供（设置保存后即时生效）
        }

        private static ServoPressUnitConverter Converter => ServoPressUnitContext.Current;

        /// <summary>步序号（1..64）</summary>
        public int StepNumber => _step.StepSortNumber;

        /// <summary>步序显示名（空名回退「步序N」）</summary>
        public string DisplayName => _step.EnsureName(_step.StepSortNumber);

        /// <summary>压接位置/目标位置（mm，静态步序参数）</summary>
        public string PressPositionText => _step.TargetPositionMm.ToString("0.00");

        /// <summary>压力下限（当前显示单位；未设置压力判定为 “—”）</summary>
        public string PressureMinText => _step.HasPressureJudge
            ? $"{Converter.FormatPressKg(_step.StepPressureMin)} {Converter.UnitName}"
            : "—";

        /// <summary>压力上限（当前显示单位；未设置压力判定为 “—”）</summary>
        public string PressureMaxText => _step.HasPressureJudge
            ? $"{Converter.FormatPressKg(_step.StepPressureMax)} {Converter.UnitName}"
            : "—";

        /// <summary>保压时间（步序静态设置时间）</summary>
        public string HoldTimeText =>
            $"{_step.StepTimeHours:00}:{_step.StepTimeMinutes:00}:{_step.StepTimeSeconds:00}.{_step.StepTimeMilliseconds:000}";

        /// <summary>该步实测最大压力</summary>
        public string MaxPressureText
        {
            get => _maxPressureText;
            private set => this.RaiseAndSetIfChanged(ref _maxPressureText, value);
        }

        /// <summary>刷新静态显示列（单位设置/语言切换后由主页调用）</summary>
        public void RefreshDisplay()
        {
            this.RaisePropertyChanged(nameof(DisplayName));
            this.RaisePropertyChanged(nameof(PressPositionText));
            this.RaisePropertyChanged(nameof(PressureMinText));
            this.RaisePropertyChanged(nameof(PressureMaxText));
            this.RaisePropertyChanged(nameof(HoldTimeText));
            this.RaisePropertyChanged(nameof(ResultText));
        }

        /// <summary>实时判定（null = 尚无采样/无判定阈值；true = OK，false = NG）</summary>
        public bool? IsOk
        {
            get => _isOk;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isOk, value);
                this.RaisePropertyChanged(nameof(ResultText));
            }
        }

        /// <summary>当前正在执行的步（用于行高亮）</summary>
        public bool IsActive
        {
            get => _isActive;
            private set => this.RaiseAndSetIfChanged(ref _isActive, value);
        }

        /// <summary>判定文本（OK/NG/—；恒显常量，与语言设置无关）</summary>
        public string ResultText => IsOk switch
        {
            true => "OK",
            false => "NG",
            _ => "—",
        };

        /// <summary>
        /// 用最新采样切片刷新实测列（<paramref name="sample"/> 为 null = 该步尚未观测到）。
        /// </summary>
        /// <param name="sample">该步切片（采样器产出）</param>
        /// <param name="currentStep">PLC 当前步序号（0 = 未运行）</param>
        public void Update(ServoPressStepSample? sample, int currentStep)
        {
            IsActive = currentStep == StepNumber;

            if (sample is null)
            {
                MaxPressureText = "—";
                IsOk = null;
                return;
            }

            MaxPressureText = $"{Converter.FormatFromKg(sample.MaxPressureKg)} {Converter.UnitName}";

            // 实时复核：与结果合成器同一口径（无阈值的维度不参与判定）
            bool ok = true;
            bool judged = false;

            if (_step.HasPressureJudge)
            {
                judged = true;
                ok &= sample.MaxPressureKg >= _step.StepPressureMin && sample.MaxPressureKg <= _step.StepPressureMax;
            }

            if (_step.HasPositionJudge)
            {
                judged = true;
                double endMm = sample.EndPositionMm;
                ok &= endMm >= _step.StepPositiosMin / 100.0 && endMm <= _step.StepPositiosMax / 100.0;
            }

            IsOk = judged ? ok : null;
        }
    }
}

// ============================================================================
//  文件：ServoPressLiveStepRowViewModel.cs
//  说明：主页步序列表行（档案步序 + 该步实时采样统计）。
//        目标列取自档案步序；实测列取自采样器的逐步切片（该步最大压力/结束位置/耗时），
//        判定按该步档案上下限实时复核（最终判定仍以结果合成器落库值为准，口径一致）。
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
        private string _endPositionText = "—";
        private string _elapsedText = "—";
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

        /// <summary>指令模式显示文字</summary>
        public string ModeText => ((ServoStepInstructionMode)_step.StepInstructioMode).ToDisplayText();

        /// <summary>目标位置（mm）</summary>
        public string TargetPositionText => (_step.StepTargetPositios / 100.0).ToString("0.00");

        /// <summary>目标压力</summary>
        public string TargetPressureText => $"{Converter.FormatPressKg(_step.StepTargetPressure)} {Converter.UnitName}";

        /// <summary>该步实测最大压力</summary>
        public string MaxPressureText
        {
            get => _maxPressureText;
            private set => this.RaiseAndSetIfChanged(ref _maxPressureText, value);
        }

        /// <summary>该步结束位置（mm）</summary>
        public string EndPositionText
        {
            get => _endPositionText;
            private set => this.RaiseAndSetIfChanged(ref _endPositionText, value);
        }

        /// <summary>该步耗时（ms）</summary>
        public string ElapsedText
        {
            get => _elapsedText;
            private set => this.RaiseAndSetIfChanged(ref _elapsedText, value);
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
                EndPositionText = "—";
                ElapsedText = "—";
                IsOk = null;
                return;
            }

            MaxPressureText = $"{Converter.FormatFromKg(sample.MaxPressureKg)} {Converter.UnitName}";
            EndPositionText = $"{sample.EndPositionMm:0.00}";
            ElapsedText = sample.ElapsedMs.ToString("F0");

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

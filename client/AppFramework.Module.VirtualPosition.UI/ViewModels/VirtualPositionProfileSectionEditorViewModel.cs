// ============================================================================
//  文件：VirtualPositionProfileSectionEditorViewModel.cs
//  说明：虚位测试模块档案段编辑器 ViewModel（镜像 TorqueTest 同名编辑器并叠加虚位专属字段）。
//        承载一个 VirtualPositionProfileSection 实例，属性直接读写该实例；变更时经
//        宿主注入的 changed 回调标脏。宿主仅经 IProfileSectionEditor 契约载入/取回段实例，
//        不认识虚位私有字段（依赖倒置）。
//        历史遗留的 TestType（过载/疲劳）、DescendingInflectionEnable（下降沿计算选项）、
//        FatigueCycleCount（疲劳循环次数）已全部下线：下降沿/拐点处理转由数据链图节点承担。
// ============================================================================

using System.Runtime.CompilerServices;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Service.Profile.Models;
using ReactiveUI;

namespace AppFramework.Module.VirtualPosition.UI.ViewModels
{
    /// <summary>
    /// 虚位档案段编辑器：把 <see cref="VirtualPositionProfileSection"/> 各字段以可绑定属性暴露给
    /// <c>VirtualPositionProfileSectionEditorView</c>，编辑直接落到载入的段实例。
    /// </summary>
    public sealed class VirtualPositionProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor
    {
        private VirtualPositionProfileSection _section = new();
        private Action _changed = () => { };

        /// <inheritdoc />
        public IModuleProfileSection? Section => _section;

        /// <inheritdoc />
        /// <remarks>
        /// 宿主每次进入编辑区都新建本实例后调用一次 <see cref="Load"/>（换段发生在绑定建立前，
        /// 无需逐项通知刷新）；传入段类型不符（异常档案）时回退默认段。
        /// </remarks>
        public void Load(IModuleProfileSection? section, Action changed)
        {
            _changed = changed ?? (() => { });
            _section = section as VirtualPositionProfileSection ?? new VirtualPositionProfileSection();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 老程序档案里与本段同名的测试参数整段覆盖（速度/角度/时间/扭矩保护/变位/启测力/减速比/采集设置）；
        /// 字段一次性写完后统一发空属性名通知刷新全部绑定，不再逐属性判断是否变化。
        /// </remarks>
        public bool ImportLegacyTestParameters(LegacyArchiveTestParameters parameters)
        {
            ArgumentNullException.ThrowIfNull(parameters);

            _section.SpeedPos = parameters.SpeedPos;
            _section.SpeedNeg = parameters.SpeedNeg;
            _section.SpaceSpeedPos = parameters.SpaceSpeedPos;
            _section.SpaceSpeedNeg = parameters.SpaceSpeedNeg;
            _section.AngleLow = parameters.AngleLow;
            _section.AngleHigh = parameters.AngleHigh;
            _section.BackPauseTime = parameters.BackPauseTime;
            _section.WaitTime = parameters.WaitTime;
            _section.SpaceTimes = parameters.SpaceTimes;
            _section.TorqueChecked = parameters.TorqueChecked;
            _section.TorqueLimitLow = parameters.TorqueLimitLow;
            _section.TorqueLimitHigh = parameters.TorqueLimitHigh;
            _section.TorqueLimitPercentLow = parameters.TorqueLimitPercentLow;
            _section.TorqueLimitPercentHigh = parameters.TorqueLimitPercentHigh;
            _section.PositionChangeEnableGo = parameters.PositionChangeEnableGo;
            _section.PositionChangeXReverseEnableGo = parameters.PositionChangeXReverseEnableGo;
            _section.PositionChangeTorqueGo = parameters.PositionChangeTorqueGo;
            _section.PositionChangePositionGo = parameters.PositionChangePositionGo;
            _section.PositionChangeXTheoryPositionGo = parameters.PositionChangeXTheoryPositionGo;
            _section.StartCheckEnableZero = parameters.StartCheckEnableZero;
            _section.StartCheckTorqueZero = parameters.StartCheckTorqueZero;
            _section.StartCheckAngleZero = parameters.StartCheckAngleZero;
            _section.StartCheckEnableTestStart = parameters.StartCheckEnableTestStart;
            _section.StartCheckTorqueTestStart = parameters.StartCheckTorqueTestStart;
            _section.ReductionRatioNumerator = parameters.ReductionRatioNumerator;
            _section.ReductionRatioDenominator = parameters.ReductionRatioDenominator;
            _section.DegInterval = parameters.DegInterval;
            _section.IsIgnoreOrigin = parameters.IsIgnoreOrigin;
            _section.IsIgnoreMutationAngle = parameters.IsIgnoreMutationAngle;
            _section.AngleMutationInterval = parameters.AngleMutationInterval;

            this.RaisePropertyChanged(string.Empty);
            _changed();
            return true;
        }

        /// <summary>字段写入：值变化才落段实例、通知视图并回调宿主标脏</summary>
        private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(current, value))
            {
                return;
            }

            assign(value);
            this.RaisePropertyChanged(name);
            _changed();
        }

        #region 速度

        public double SpeedPos
        {
            get => _section.SpeedPos;
            set => Set(value, _section.SpeedPos, v => _section.SpeedPos = v);
        }

        public double SpeedNeg
        {
            get => _section.SpeedNeg;
            set => Set(value, _section.SpeedNeg, v => _section.SpeedNeg = v);
        }

        public double SpaceSpeedPos
        {
            get => _section.SpaceSpeedPos;
            set => Set(value, _section.SpaceSpeedPos, v => _section.SpaceSpeedPos = v);
        }

        public double SpaceSpeedNeg
        {
            get => _section.SpaceSpeedNeg;
            set => Set(value, _section.SpaceSpeedNeg, v => _section.SpaceSpeedNeg = v);
        }

        #endregion

        #region 角度与时间

        public double AngleLow
        {
            get => _section.AngleLow;
            set => Set(value, _section.AngleLow, v => _section.AngleLow = v);
        }

        public double AngleHigh
        {
            get => _section.AngleHigh;
            set => Set(value, _section.AngleHigh, v => _section.AngleHigh = v);
        }

        public double BackPauseTime
        {
            get => _section.BackPauseTime;
            set => Set(value, _section.BackPauseTime, v => _section.BackPauseTime = v);
        }

        public double WaitTime
        {
            get => _section.WaitTime;
            set => Set(value, _section.WaitTime, v => _section.WaitTime = v);
        }

        public int SpaceTimes
        {
            get => _section.SpaceTimes;
            set => Set(value, _section.SpaceTimes, v => _section.SpaceTimes = v);
        }

        #endregion

        #region 力值保护

        public bool TorqueChecked
        {
            get => _section.TorqueChecked;
            set => Set(value, _section.TorqueChecked, v => _section.TorqueChecked = v);
        }

        public double TorqueLimitLow
        {
            get => _section.TorqueLimitLow;
            set => Set(value, _section.TorqueLimitLow, v => _section.TorqueLimitLow = v);
        }

        public double TorqueLimitHigh
        {
            get => _section.TorqueLimitHigh;
            set => Set(value, _section.TorqueLimitHigh, v => _section.TorqueLimitHigh = v);
        }

        public double TorqueLimitPercentHigh
        {
            get => _section.TorqueLimitPercentHigh;
            set => Set(value, _section.TorqueLimitPercentHigh, v => _section.TorqueLimitPercentHigh = v);
        }

        public double TorqueLimitPercentLow
        {
            get => _section.TorqueLimitPercentLow;
            set => Set(value, _section.TorqueLimitPercentLow, v => _section.TorqueLimitPercentLow = v);
        }

        #endregion

        #region 变位检测

        public bool PositionChangeEnableGo
        {
            get => _section.PositionChangeEnableGo;
            set => Set(value, _section.PositionChangeEnableGo, v => _section.PositionChangeEnableGo = v);
        }

        public double PositionChangeTorqueGo
        {
            get => _section.PositionChangeTorqueGo;
            set => Set(value, _section.PositionChangeTorqueGo, v => _section.PositionChangeTorqueGo = v);
        }

        public double PositionChangePositionGo
        {
            get => _section.PositionChangePositionGo;
            set => Set(value, _section.PositionChangePositionGo, v => _section.PositionChangePositionGo = v);
        }

        public double PositionChangeXTheoryPositionGo
        {
            get => _section.PositionChangeXTheoryPositionGo;
            set => Set(value, _section.PositionChangeXTheoryPositionGo, v => _section.PositionChangeXTheoryPositionGo = v);
        }

        public bool PositionChangeXReverseEnableGo
        {
            get => _section.PositionChangeXReverseEnableGo;
            set => Set(value, _section.PositionChangeXReverseEnableGo, v => _section.PositionChangeXReverseEnableGo = v);
        }

        #endregion

        #region 启测力检测

        public bool StartCheckEnableZero
        {
            get => _section.StartCheckEnableZero;
            set => Set(value, _section.StartCheckEnableZero, v => _section.StartCheckEnableZero = v);
        }

        public double StartCheckTorqueZero
        {
            get => _section.StartCheckTorqueZero;
            set => Set(value, _section.StartCheckTorqueZero, v => _section.StartCheckTorqueZero = v);
        }

        public double StartCheckAngleZero
        {
            get => _section.StartCheckAngleZero;
            set => Set(value, _section.StartCheckAngleZero, v => _section.StartCheckAngleZero = v);
        }

        public bool StartCheckEnableTestStart
        {
            get => _section.StartCheckEnableTestStart;
            set => Set(value, _section.StartCheckEnableTestStart, v => _section.StartCheckEnableTestStart = v);
        }

        public double StartCheckTorqueTestStart
        {
            get => _section.StartCheckTorqueTestStart;
            set => Set(value, _section.StartCheckTorqueTestStart, v => _section.StartCheckTorqueTestStart = v);
        }

        #endregion

        #region 电机减速比

        public int ReductionRatioNumerator
        {
            get => _section.ReductionRatioNumerator;
            set => Set(value, _section.ReductionRatioNumerator, v => _section.ReductionRatioNumerator = v);
        }

        public int ReductionRatioDenominator
        {
            get => _section.ReductionRatioDenominator;
            set => Set(value, _section.ReductionRatioDenominator, v => _section.ReductionRatioDenominator = v);
        }

        #endregion

        #region 采集设置（自旧档案通用段下移）

        public double DegInterval
        {
            get => _section.DegInterval;
            set => Set(value, _section.DegInterval, v => _section.DegInterval = v);
        }

        public bool IsIgnoreOrigin
        {
            get => _section.IsIgnoreOrigin;
            set => Set(value, _section.IsIgnoreOrigin, v => _section.IsIgnoreOrigin = v);
        }

        public bool IsIgnoreMutationAngle
        {
            get => _section.IsIgnoreMutationAngle;
            set => Set(value, _section.IsIgnoreMutationAngle, v => _section.IsIgnoreMutationAngle = v);
        }

        public double AngleMutationInterval
        {
            get => _section.AngleMutationInterval;
            set => Set(value, _section.AngleMutationInterval, v => _section.AngleMutationInterval = v);
        }

        #endregion
    }
}

// ============================================================================
//  文件：ServoPressProfileSectionEditorViewModel.cs
//  说明：伺服压机档案段编辑器 ViewModel（步序管理页）。
//        承载一个 ServoPressProfileSection 实例，步序以 ServoPressStepRowViewModel
//        代理行编辑（属性直接读写模型，变更即回调宿主标脏）。
//        页面本身只管理「档案列表」：卡片展示 + 新增/修改/复制/删除/上下移/清空；
//        参数明细改由编辑弹窗承担（开窗在视图侧，本 VM 只经 EditorOpener 发意图）。
//        上限 <see cref="ServoPressStep.MaxSteps"/> = 64 步：新增/复制越限即拒绝并提示；
//        删除/上移/下移后步序号自动重排 1..N（PLC H 区按序号定位，序号必须连续）。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Service.Profile.Models;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 伺服压机档案段编辑器：步序档案卡片列表（新增/修改/复制/删除/上下移/清空）。
    /// 参数明细不在本页编辑，由 <c>ServoPressStepEditorWindow</c> 弹窗承担
    /// （显隐矩阵来自 <see cref="ServoPressStepFieldRules"/>，开窗在视图侧）。
    /// 宿主仅经 <see cref="IProfileSectionEditor"/> 契约载入/取回段实例，不认识本模块私有字段。
    /// </summary>
    public sealed class ServoPressProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor
    {
        private ServoPressProfileSection _section = new();
        private Action _changed = () => { };
        private ServoPressStepRowViewModel? _selectedStep;
        private string _hint = string.Empty;
        private bool _languageAttached;

        /// <inheritdoc />
        public IModuleProfileSection? Section => _section;

        /// <summary>步序行集合（与 <see cref="ServoPressProfileSection.Steps"/> 同序）</summary>
        public ObservableCollection<ServoPressStepRowViewModel> Steps { get; } = [];

        /// <summary>提示文本（步序上限/空列表等，空串 = 不显示）</summary>
        public string Hint
        {
            get => _hint;
            private set => this.RaiseAndSetIfChanged(ref _hint, value);
        }

        /// <summary>当前选中步（卡片高亮对象，也是「修改」/双击的编辑目标）</summary>
        public ServoPressStepRowViewModel? SelectedStep
        {
            get => _selectedStep;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedStep, value);
                this.RaisePropertyChanged(nameof(CanEditSelected));
            }
        }

        /// <summary>是否已达到步序上限（新增/复制按钮据此禁用）</summary>
        public bool IsStepLimitReached => Steps.Count >= ServoPressStep.MaxSteps;

        /// <summary>是否选中了可编辑的步（「修改」按钮据此禁用，无选中不开窗）</summary>
        public bool CanEditSelected => SelectedStep is not null;

        // 下拉选项与「模式 → 生效参数」显隐判据全部下沉到 ServoPressStepRowViewModel：
        // 编辑弹窗的 DataContext 就是单个行代理，选项表与可见性只有跟着行走才取到。

        /// <summary>档案整轮超时（秒；从启动触发到全部步序完成的兜底上限）</summary>
        public int OverallTimeoutSeconds
        {
            get => _section.OverallTimeoutSeconds;
            set
            {
                if (_section.OverallTimeoutSeconds == value)
                {
                    return;
                }

                _section.OverallTimeoutSeconds = value;
                this.RaisePropertyChanged();
                _changed();
            }
        }

        /// <summary>条码校验正则（空 = 不校验，仅要求非空条码）</summary>
        public string SerialNumberPattern
        {
            get => _section.SerialNumberPattern;
            set
            {
                if (_section.SerialNumberPattern == value)
                {
                    return;
                }

                _section.SerialNumberPattern = value ?? string.Empty;
                this.RaisePropertyChanged();
                _changed();
            }
        }

        /// <summary>
        /// 编辑开窗委托（视图侧注入）：以该行的模型为副本源模态打开参数编辑窗，
        /// 返回 true = 用户点「确定」且已写回该行。VM 不认识窗口类型，
        /// 弹窗取消不产生任何副作用（工作副本就地丢弃）。
        /// </summary>
        public Func<ServoPressStepRowViewModel, bool>? EditorOpener { get; set; }

        /// <summary>编辑选中步命令（双击卡片与「修改」按钮同一出口）</summary>
        public ReactiveCommand<RxVoid, RxVoid> EditStepCommand { get; }

        /// <summary>新增步序命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddStepCommand { get; }

        /// <summary>复制选中步命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> CloneStepCommand { get; }

        /// <summary>删除选中步命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> RemoveStepCommand { get; }

        /// <summary>上移选中步命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> MoveUpCommand { get; }

        /// <summary>下移选中步命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> MoveDownCommand { get; }

        /// <summary>清空全部步序命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearStepsCommand { get; }

        /// <summary>构造：建立命令（视图由宿主反射创建 VM 后绑定）</summary>
        public ServoPressProfileSectionEditorViewModel()
        {
            AddStepCommand = ReactiveCommand.Create(AddStep);
            EditStepCommand = ReactiveCommand.Create(EditStep);
            CloneStepCommand = ReactiveCommand.Create(CloneStep);
            RemoveStepCommand = ReactiveCommand.Create(RemoveStep);
            MoveUpCommand = ReactiveCommand.Create(() => Move(-1));
            MoveDownCommand = ReactiveCommand.Create(() => Move(1));
            ClearStepsCommand = ReactiveCommand.Create(ClearSteps);
        }

        /// <inheritdoc />
        /// <remarks>宿主每次进入编辑区新建本实例后调用一次 <see cref="Load"/>（换段发生在绑定建立前，
        /// 无需逐项通知刷新）；传入段类型不符（异常档案）时回退默认段。</remarks>
        public void Load(IModuleProfileSection? section, Action changed)
        {
            _changed = changed ?? (() => { });

            _section = section as ServoPressProfileSection ?? new ServoPressProfileSection();
            _section.Steps ??= [];

            // 传入段可能来自旧版本/损坏档案：排序并重排序号，保证 1..N 连续且 ≤ 64
            if (_section.Steps.Count > ServoPressStep.MaxSteps)
            {
                _section.Steps.RemoveRange(
                    ServoPressStep.MaxSteps,
                    _section.Steps.Count - ServoPressStep.MaxSteps);
            }

            _section.Steps = [.. _section.Steps.OrderBy(step => step.StepSortNumber)];

            Steps.Clear();
            foreach (ServoPressStep step in _section.Steps)
            {
                Steps.Add(CreateRow(step));
            }

            Renumber();
            SelectedStep = Steps.FirstOrDefault();
            this.RaisePropertyChanged(nameof(OverallTimeoutSeconds));
            this.RaisePropertyChanged(nameof(SerialNumberPattern));
            RaiseLimitState();
            this.RaisePropertyChanged(nameof(CanEditSelected));
            // 卡片空态与计数文案绑 Steps.Count：载入换段不走结构变更收尾，需在此显式重报
            this.RaisePropertyChanged(nameof(Steps));
            UpdateHint();
        }

        /// <summary>创建一行代理（变更回调统一回本编辑器标脏）</summary>
        private ServoPressStepRowViewModel CreateRow(ServoPressStep step) =>
            new(step, OnRowChanged);

        private void OnRowChanged() => _changed();

        /// <summary>
        /// 新增步序：默认位置模式 + 完成即到位置，并立即打开编辑弹窗（引导「新增即设置」）；
        /// 用户在弹窗点取消则回滚本次新增，列表不留半成品空步。
        /// </summary>
        private void AddStep()
        {
            if (IsStepLimitReached)
            {
                UpdateHint();
                return;
            }

            ServoPressStep step = new()
            {
                StepSortNumber = Steps.Count + 1,
                StepInstructioMode = (int)ServoStepInstructionMode.PositionMode,
                StepCompletionConditions = (int)ServoStepCompletionCondition.ReachTheTargetPosition,
            };

            ServoPressStepRowViewModel row = CreateRow(step);
            Steps.Add(row);
            SelectedStep = row;

            if (EditorOpener is not null && !EditorOpener(row))
            {
                Steps.Remove(row);
            }

            AfterStructureChanged();
        }

        /// <summary>编辑选中步（双击卡片与「修改」命令共用，确定与否由视图侧弹窗返回）</summary>
        private void EditStep()
        {
            if (SelectedStep is { } row)
            {
                EditorOpener?.Invoke(row);
            }
        }

        /// <summary>复制选中步（序号在重排后重新分配，显示名追加副本标记）</summary>
        private void CloneStep()
        {
            if (SelectedStep is null || IsStepLimitReached)
            {
                UpdateHint();
                return;
            }

            ServoPressStep copy = SelectedStep.Model.Clone();
            copy.StepName = SelectedStep.Model.EnsureName(SelectedStep.Model.StepSortNumber) + "*";

            int insertAt = Steps.IndexOf(SelectedStep) + 1;
            Steps.Insert(insertAt, CreateRow(copy));
            SelectedStep = Steps[insertAt];
            AfterStructureChanged();
        }

        /// <summary>删除选中步（至少保留 0 步，空步序在启动时被状态机拦截并提示）</summary>
        private void RemoveStep()
        {
            if (SelectedStep is null)
            {
                return;
            }

            int index = Steps.IndexOf(SelectedStep);
            Steps.RemoveAt(index);
            SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(index, Steps.Count - 1)];
            AfterStructureChanged();
        }

        /// <summary>上移/下移选中步（direction = -1 上移，+1 下移）</summary>
        private void Move(int direction)
        {
            if (SelectedStep is null)
            {
                return;
            }

            int index = Steps.IndexOf(SelectedStep);
            int target = index + direction;
            if (target < 0 || target >= Steps.Count)
            {
                return;
            }

            ServoPressStepRowViewModel moving = SelectedStep;
            Steps.Move(index, target);
            SelectedStep = moving;
            AfterStructureChanged();
        }

        /// <summary>清空全部步序</summary>
        private void ClearSteps()
        {
            Steps.Clear();
            SelectedStep = null;
            AfterStructureChanged();
        }

        /// <summary>结构变化收尾：同步模型列表 → 重排序号 → 标脏 → 刷新提示</summary>
        private void AfterStructureChanged()
        {
            _section.Steps = [.. Steps.Select(row => row.Model)];
            Renumber();
            _changed();
            RaiseLimitState();
            UpdateHint();
            this.RaisePropertyChanged(nameof(Steps));
        }

        /// <summary>步序号重排 1..N（PLC H 区按序号定位，跳号会让后续步写错基址）</summary>
        private void Renumber()
        {
            for (int i = 0; i < Steps.Count; i++)
            {
                Steps[i].Model.StepSortNumber = i + 1;
                Steps[i].RefreshDisplay();
            }
        }

        private void RaiseLimitState() => this.RaisePropertyChanged(nameof(IsStepLimitReached));

        /// <summary>提示：无步序 / 已达上限（两个条件互斥，都不满足则清空提示）</summary>
        private void UpdateHint()
        {
            if (Steps.Count == 0)
            {
                Hint = LanguageManager.Instance["SP_Err_NoStep"];
            }
            else if (IsStepLimitReached)
            {
                Hint = string.Format(LanguageManager.Instance["SP_Err_StepLimit"], ServoPressStep.MaxSteps);
            }
            else
            {
                Hint = string.Empty;
            }
        }

        /// <summary>
        /// 挂钩语言切换（视图 Loaded 时调用）：卡片与弹窗里的枚举文字、模式引导与标签
        /// 都由 VM 取词，不挂钩则切语言后这些文字会停在旧语言。
        /// 幂等写法：重复 Loaded 不会叠挂同一个处理器。
        /// </summary>
        public void AttachLanguageListener()
        {
            if (_languageAttached)
            {
                return;
            }

            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
            _languageAttached = true;
        }

        /// <summary>除钩语言切换（视图 Unloaded 时调用）：档案页反复进出不得泄漏编辑器与行代理。</summary>
        public void DetachLanguageListener()
        {
            if (!_languageAttached)
            {
                return;
            }

            LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
            _languageAttached = false;
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 索引器变化即语言切换（LanguageManager 切文化后以 "item[]" 通知全量取词失效）
            if (e.PropertyName == "item[]")
            {
                ExecuteOnUIThread(RefreshRows);
            }
        }

        /// <summary>重算全部行的只读显示列（枚举文字/标签/引导/校验随语言与结构变更同步）</summary>
        private void RefreshRows()
        {
            foreach (ServoPressStepRowViewModel row in Steps)
            {
                row.RefreshDisplay();
            }
        }
    }

    /// <summary>
    /// 单步编辑代理：属性直接读写 <see cref="ServoPressStep"/> 模型，
    /// 变更即通知视图并回调编辑器标脏（模型是唯一事实源，避免两份状态漂移）。
    /// 它同时是步序编辑弹窗的 DataContext：下拉选项、「模式 × 完成条件 → 生效参数」
    /// 显隐位图、随模式改名的标签、模式引导与校验文案均在此产出，
    /// 判据全部取自 <see cref="ServoPressStepFieldRules"/>，视图只绑不判。
    /// </summary>
    public sealed class ServoPressStepRowViewModel : ViewModelBase
    {
        private readonly Action _changed;
        private readonly ObservableCollection<string> _completionOptions;

        /// <param name="model">被代理的步序模型</param>
        /// <param name="changed">变更回调（编辑器标脏）</param>
        public ServoPressStepRowViewModel(ServoPressStep model, Action changed)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _changed = changed ?? (() => { });

            // 完成条件第 3 项在压力下读「时间到达」、在速度下读「压力到达」：
            // 只原地 Replace 该项、不换集合实例，避免 WPF 重挂 ItemsSource 把 SelectedIndex 洗掉
            _completionOptions = [.. BuildOptions<ServoStepCompletionCondition>()];
            ApplyCompletionOptionText();
        }

        /// <summary>被代理的步序模型（编辑器写回档案段用）</summary>
        public ServoPressStep Model { get; }

        // ===== 下拉选项（索引 = 枚举值，与 PLC 寄存器取值一致；自编辑器 VM 下沉至此） =====

        /// <summary>触发条件选项</summary>
        public IReadOnlyList<string> TriggerConditionOptions { get; } = BuildOptions<ServoStepTriggerCondition>();

        /// <summary>指令模式选项</summary>
        public IReadOnlyList<string> InstructionModeOptions { get; } = BuildOptions<ServoStepInstructionMode>();

        /// <summary>完成输出信号选项（SO0..SO7）</summary>
        public IReadOnlyList<string> CompletionOutputOptions { get; } = BuildOptions<ServoStepCompletedOutputSignal>();

        /// <summary>位置模式选项（绝对/相对）</summary>
        public IReadOnlyList<string> PositionModeOptions { get; } = BuildOptions<ServoStepPositionMode>();

        /// <summary>完成条件选项（第 3 项文字随指令模式改名，集合实例不换）</summary>
        public IReadOnlyList<string> CompletionConditionOptions => _completionOptions;

        // ===== 「指令模式 × 完成条件 → 生效参数」显隐位图（判据见 ServoPressStepFieldRules） =====

        /// <summary>当前模式/完成条件组合的生效位图</summary>
        public ServoPressStepFieldRules.Matrix Fields =>
            ServoPressStepFieldRules.Resolve(Model.StepInstructioMode, Model.StepCompletionConditions);

        /// <summary>完成条件（H+2）是否生效：仅压力/速度模式</summary>
        public bool ShowCompletion => Fields.Completion;

        /// <summary>位置模式选择（H+10）是否生效（与目标位置同进同退）</summary>
        public bool ShowPositionMode => Fields.PositionAndMode;

        /// <summary>目标位置（H+11/12）是否生效</summary>
        public bool ShowTargetPosition => Fields.PositionAndMode;

        /// <summary>速度/速度限制/回退速度（H+15）是否生效</summary>
        public bool ShowSpeed => Fields.Speed;

        /// <summary>加速时间（H+16）是否生效：仅位置/速度模式</summary>
        public bool ShowAcceleration => Fields.Acceleration;

        /// <summary>减速时间（H+17）是否生效：仅位置模式</summary>
        public bool ShowDeceleration => Fields.Deceleration;

        /// <summary>目标压力（H+20/21）是否生效</summary>
        public bool ShowTargetPressure => Fields.TargetPressure;

        /// <summary>PID 增益与系数（H+22/23/24/26）是否生效：仅压力模式</summary>
        public bool ShowPid => Fields.Pid;

        /// <summary>保压/限制/等待时间（H+36..39）是否生效</summary>
        public bool ShowTime => Fields.Time;

        /// <summary>「运动参数」整组是否显示（组内全折叠时组标题一并折叠）</summary>
        public bool ShowMotionGroup => Fields.Speed || Fields.Acceleration || Fields.Deceleration || Fields.PositionAndMode;

        /// <summary>「压力与 PID」整组是否显示</summary>
        public bool ShowPressureGroup => Fields.TargetPressure || Fields.Pid;

        /// <summary>速度字段标签（同一个寄存器三种语义：下压速度 / 速度限制 / 回退速度）</summary>
        public string SpeedLabel => Text(ServoPressStepFieldRules.SpeedLabelKey(Model.StepInstructioMode));

        /// <summary>时间字段标签（恒压限制时间 / PID 保压时间 / 锁轴等待时间）</summary>
        public string TimeLabel => Text(ServoPressStepFieldRules.TimeLabelKey(
            Model.StepInstructioMode, Model.StepCompletionConditions));

        /// <summary>本模式的设置引导（说清这次要设哪几项、按什么顺序）</summary>
        public string ModeGuideText => Text(ServoPressStepFieldRules.ModeGuideKey(Model.StepInstructioMode));

        /// <summary>判定上下限颠倒（唯一阻断「确定」的硬错误：写进 PLC 也判不出结果）</summary>
        public string JudgeError =>
            Model.StepPositiosMin > Model.StepPositiosMax || Model.StepPressureMin > Model.StepPressureMax
                ? Text("SP_Err_JudgeOrder")
                : string.Empty;

        /// <summary>弹窗「确定」可用性</summary>
        public bool CanCommit => JudgeError.Length == 0;

        /// <summary>生效项仍停留在缺省值的提醒（只提示不阻断，判据与顺序见 rules）</summary>
        public string RequiredWarning =>
            ServoPressStepFieldRules.FirstRequiredWarningKey(Fields, Model) is { } key ? Text(key) : string.Empty;

        /// <summary>步序号（重排时由编辑器统一写回）</summary>
        public int StepSortNumber => Model.StepSortNumber;

        /// <summary>步序显示名（空则显示「步序N」）</summary>
        public string StepName
        {
            get => Model.StepName;
            set => Set(value ?? string.Empty, Model.StepName, v => Model.StepName = v);
        }

        /// <summary>列表显示名（空名回退「步序N」）</summary>
        public string DisplayName => Model.EnsureName(Model.StepSortNumber);

        /// <summary>触发条件（枚举取值）</summary>
        public int StepTriggerConditions
        {
            get => Model.StepTriggerConditions;
            set => Set(value, Model.StepTriggerConditions, v => Model.StepTriggerConditions = v);
        }

        /// <summary>指令模式（枚举取值）</summary>
        public int StepInstructioMode
        {
            get => Model.StepInstructioMode;
            set => Set(value, Model.StepInstructioMode, v => Model.StepInstructioMode = v);
        }

        /// <summary>完成条件（枚举取值）</summary>
        public int StepCompletionConditions
        {
            get => Model.StepCompletionConditions;
            set => Set(value, Model.StepCompletionConditions, v => Model.StepCompletionConditions = v);
        }

        /// <summary>完成输出信号（SO0..SO7）</summary>
        public int StepCompletionOutputSignal
        {
            get => Model.StepCompletionOutputSignal;
            set => Set(value, Model.StepCompletionOutputSignal, v => Model.StepCompletionOutputSignal = v);
        }

        /// <summary>光幕信号使能（0/1）</summary>
        public int StepLightCurtainSignalEnable
        {
            get => Model.StepLightCurtainSignalEnable;
            set => Set(value, Model.StepLightCurtainSignalEnable, v => Model.StepLightCurtainSignalEnable = v);
        }

        /// <summary>位置模式（0 = 绝对，1 = 相对）</summary>
        public int StepPositiosMode
        {
            get => Model.StepPositiosMode;
            set => Set(value, Model.StepPositiosMode, v => Model.StepPositiosMode = v);
        }

        /// <summary>目标位置（mm；写 PLC 时换算 0.001mm 定点）</summary>
        public double StepTargetPositionMm
        {
            get => Model.StepTargetPositios / 1000.0;
            set => Set(
                (int)Math.Round(value * 1000.0),
                Model.StepTargetPositios,
                v => Model.StepTargetPositios = v);
        }

        /// <summary>速度限制</summary>
        public int StepSpeedLimit
        {
            get => Model.StepSpeedLimit;
            set => Set(value, Model.StepSpeedLimit, v => Model.StepSpeedLimit = v);
        }

        /// <summary>加速时间</summary>
        public int StepAccelerationTime
        {
            get => Model.StepAccelerationTime;
            set => Set(value, Model.StepAccelerationTime, v => Model.StepAccelerationTime = v);
        }

        /// <summary>减速时间</summary>
        public int StepDecelerationTime
        {
            get => Model.StepDecelerationTime;
            set => Set(value, Model.StepDecelerationTime, v => Model.StepDecelerationTime = v);
        }

        /// <summary>目标压力</summary>
        public int StepTargetPressure
        {
            get => Model.StepTargetPressure;
            set => Set(value, Model.StepTargetPressure, v => Model.StepTargetPressure = v);
        }

        /// <summary>PID 比例增益</summary>
        public int StepPidProportionalGain
        {
            get => Model.StepPidProportionalGain;
            set => Set(value, Model.StepPidProportionalGain, v => Model.StepPidProportionalGain = v);
        }

        /// <summary>PID 积分增益</summary>
        public int StepPidIntegralGain
        {
            get => Model.StepPidIntegralGain;
            set => Set(value, Model.StepPidIntegralGain, v => Model.StepPidIntegralGain = v);
        }

        /// <summary>PID 微分增益</summary>
        public int StepPidDifferentialGain
        {
            get => Model.StepPidDifferentialGain;
            set => Set(value, Model.StepPidDifferentialGain, v => Model.StepPidDifferentialGain = v);
        }

        /// <summary>PID 系数</summary>
        public int StepPidCoefficient
        {
            get => Model.StepPidCoefficient;
            set => Set(value, Model.StepPidCoefficient, v => Model.StepPidCoefficient = v);
        }

        /// <summary>保压/等待——小时</summary>
        public int StepTimeHours
        {
            get => Model.StepTimeHours;
            set => Set(value, Model.StepTimeHours, v => Model.StepTimeHours = v);
        }

        /// <summary>保压/等待——分</summary>
        public int StepTimeMinutes
        {
            get => Model.StepTimeMinutes;
            set => Set(value, Model.StepTimeMinutes, v => Model.StepTimeMinutes = v);
        }

        /// <summary>保压/等待——秒</summary>
        public int StepTimeSeconds
        {
            get => Model.StepTimeSeconds;
            set => Set(value, Model.StepTimeSeconds, v => Model.StepTimeSeconds = v);
        }

        /// <summary>保压/等待——毫秒</summary>
        public int StepTimeMilliseconds
        {
            get => Model.StepTimeMilliseconds;
            set => Set(value, Model.StepTimeMilliseconds, v => Model.StepTimeMilliseconds = v);
        }

        /// <summary>判定位置下限（mm）</summary>
        public double StepPositionMinMm
        {
            get => Model.StepPositiosMin / 1000.0;
            set => Set((int)Math.Round(value * 1000.0), Model.StepPositiosMin, v => Model.StepPositiosMin = v);
        }

        /// <summary>判定位置上限（mm；999.999 = 不限）</summary>
        public double StepPositionMaxMm
        {
            get => Model.StepPositiosMax / 1000.0;
            set => Set((int)Math.Round(value * 1000.0), Model.StepPositiosMax, v => Model.StepPositiosMax = v);
        }

        /// <summary>判定压力下限</summary>
        public int StepPressureMin
        {
            get => Model.StepPressureMin;
            set => Set(value, Model.StepPressureMin, v => Model.StepPressureMin = v);
        }

        /// <summary>判定压力上限</summary>
        public int StepPressureMax
        {
            get => Model.StepPressureMax;
            set => Set(value, Model.StepPressureMax, v => Model.StepPressureMax = v);
        }

        // ===== 只读显示列（列表用；编辑后由 RefreshDisplay 统一刷新） =====

        /// <summary>指令模式显示文字</summary>
        public string ModeText => ((ServoStepInstructionMode)Model.StepInstructioMode).ToDisplayText();

        /// <summary>触发条件显示文字</summary>
        public string TriggerText => ((ServoStepTriggerCondition)Model.StepTriggerConditions).ToDisplayText();

        /// <summary>完成条件显示文字</summary>
        public string CompletionText => ((ServoStepCompletionCondition)Model.StepCompletionConditions).ToDisplayText();

        /// <summary>目标位置显示（mm）</summary>
        public string TargetPositionText => (Model.StepTargetPositios / 1000.0).ToString("0.###");

        /// <summary>目标压力显示（卡片与弹窗的「压力类模式」摘要，不换算单位、与 PLC 原值一致）</summary>
        public string TargetPressureText => Model.StepTargetPressure.ToString();

        /// <summary>保压/等待时间显示</summary>
        public string TimeText =>
            $"{Model.StepTimeHours:00}:{Model.StepTimeMinutes:00}:{Model.StepTimeSeconds:00}.{Model.StepTimeMilliseconds:000}";

        /// <summary>判定位置区间显示（mm）</summary>
        public string PositionRangeText =>
            Model.HasPositionJudge
                ? $"{Model.StepPositiosMin / 1000.0:0.###} ~ {Model.StepPositiosMax / 1000.0:0.###}"
                : "—";

        /// <summary>判定压力区间显示</summary>
        public string PressureRangeText =>
            Model.HasPressureJudge
                ? $"{Model.StepPressureMin} ~ {Model.StepPressureMax}"
                : "—";

        /// <summary>刷新全部只读显示列（结构变化/语言切换后由编辑器调用）</summary>
        public void RefreshDisplay()
        {
            this.RaisePropertyChanged(nameof(StepSortNumber));
            this.RaisePropertyChanged(nameof(DisplayName));
            this.RaisePropertyChanged(nameof(ModeText));
            this.RaisePropertyChanged(nameof(TriggerText));
            this.RaisePropertyChanged(nameof(CompletionText));
            this.RaisePropertyChanged(nameof(TargetPositionText));
            this.RaisePropertyChanged(nameof(TargetPressureText));
            this.RaisePropertyChanged(nameof(TimeText));
            this.RaisePropertyChanged(nameof(PositionRangeText));
            this.RaisePropertyChanged(nameof(PressureRangeText));
            RaiseVisibility();
        }

        /// <summary>字段写入：值变化才落模型、通知视图并回调标脏</summary>
        private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(current, value))
            {
                return;
            }

            assign(value);
            this.RaisePropertyChanged(name);
            RefreshDisplay();
            _changed();
        }

        /// <summary>
        /// 把完成条件第 3 项改成本模式下的语义文字（压力=时间到达、速度=压力到达）。
        /// 只在文字真的变了时 Replace：换集合实例会重置 ComboBox 选中态并反写模型。
        /// </summary>
        private void ApplyCompletionOptionText()
        {
            int index = (int)ServoStepCompletionCondition.ReachTheTimeOrReachThePressure;
            string text = Text(ServoPressStepFieldRules.CompletionOptionKey(Model.StepInstructioMode, index));
            if (_completionOptions[index] != text)
            {
                _completionOptions[index] = text;
            }
        }

        /// <summary>
        /// 重算模式相关全部派生项（显隐/标签/引导/校验）并通知视图：
        /// 改指令模式或完成条件即触发（由 RefreshDisplay 统一呼叫），
        /// 等价于老程序「切下拉 → EnableUIControls」但判据集中在逻辑层。
        /// </summary>
        private void RaiseVisibility()
        {
            foreach (string name in DerivedPropertyNames)
            {
                this.RaisePropertyChanged(name);
            }

            ApplyCompletionOptionText();
        }

        /// <summary>需随指令模式/完成条件重算的派生属性名表（避免逐处手写 raise 漏项）</summary>
        private static readonly string[] DerivedPropertyNames =
        [
            nameof(Fields), nameof(ShowCompletion), nameof(ShowPositionMode), nameof(ShowTargetPosition),
            nameof(ShowSpeed), nameof(ShowAcceleration), nameof(ShowDeceleration), nameof(ShowTargetPressure),
            nameof(ShowPid), nameof(ShowTime), nameof(ShowMotionGroup), nameof(ShowPressureGroup),
            nameof(SpeedLabel), nameof(TimeLabel), nameof(ModeGuideText),
            nameof(JudgeError), nameof(CanCommit), nameof(RequiredWarning),
        ];

        /// <summary>取词（缺键由 LanguageManager 防呆返回占位，不抛异常）</summary>
        private static string Text(string key) => LanguageManager.Instance[key];

        /// <summary>按枚举值全量生成显示文字选项（索引 = 枚举值，与 PLC 寄存器取值一致）</summary>
        private static IReadOnlyList<string> BuildOptions<TEnum>() where TEnum : struct, Enum
        {
            int max = Enum.GetValues<TEnum>().Max(value => Convert.ToInt32(value));
            List<string> options = [];
            for (int i = 0; i <= max; i++)
            {
                options.Add(string.Empty);
            }

            foreach (TEnum value in Enum.GetValues<TEnum>())
            {
                options[Convert.ToInt32(value)] = ToDisplayText(value);
            }

            return options;
        }

        /// <summary>枚举显示文字分派（逻辑层提供各枚举的扩展方法）</summary>
        private static string ToDisplayText<TEnum>(TEnum value) where TEnum : struct, Enum => value switch
        {
            ServoStepTriggerCondition trigger => trigger.ToDisplayText(),
            ServoStepInstructionMode mode => mode.ToDisplayText(),
            ServoStepCompletionCondition completion => completion.ToDisplayText(),
            ServoStepCompletedOutputSignal output => $"SO{(int)output}",
            ServoStepPositionMode position => position.ToDisplayText(),
            _ => value.ToString(),
        };
    }
}

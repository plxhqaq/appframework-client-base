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
using AppFramework.Data.Processing.Models;
using AppFramework.Module;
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
    public sealed class ServoPressProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor, IGraphAwareProfileSectionEditor
    {
        private ServoPressProfileSection _section = new();
        private Action _changed = () => { };
        private ProcessingGraphDefinition? _dataGraph;
        private Action? _graphChanged;
        private string _rangeSyncSummary = string.Empty;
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

        /// <summary>一键同步全部绑定（压机步序压力范围 → 数据链输出范围）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SyncAllToGraphCommand { get; }

        /// <summary>一键同步全部绑定（数据链输出范围 → 压机步序压力范围）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SyncAllFromGraphCommand { get; }

        /// <summary>范围同步摘要（显示绑定/差异提示）</summary>
        public string RangeSyncSummary
        {
            get => _rangeSyncSummary;
            private set => this.RaiseAndSetIfChanged(ref _rangeSyncSummary, value);
        }

        /// <summary>显式维护的范围同步绑定行（数据链输出节点 ↔ 步序 ↔ 目标输入源）</summary>
        public ObservableCollection<RangeSyncBindingRowViewModel> RangeSyncBindingRows { get; } = [];

        /// <summary>显式添加一条范围同步绑定（需用户主动点击，不做隐式创建）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddRangeSyncBindingCommand { get; }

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
            SyncAllToGraphCommand = ReactiveCommand.Create(SyncAllStepToGraph);
            SyncAllFromGraphCommand = ReactiveCommand.Create(SyncAllGraphToStep);
            AddRangeSyncBindingCommand = ReactiveCommand.Create(AddRangeSyncBinding);
        }

        /// <inheritdoc />
        public void AttachDataGraph(ProcessingGraphDefinition graph, Action graphChanged)
        {
            _dataGraph = graph;
            _graphChanged = graphChanged ?? (() => { });
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
        }

        /// <inheritdoc />
        /// <remarks>宿主每次进入编辑区新建本实例后调用一次 <see cref="Load"/>（换段发生在绑定建立前，
        /// 无需逐项通知刷新）；传入段类型不符（异常档案）时回退默认段。</remarks>
        public void Load(IModuleProfileSection? section, Action changed)
        {
            _changed = changed ?? (() => { });

            _section = section as ServoPressProfileSection ?? new ServoPressProfileSection();
            _section.Steps ??= [];
            _section.RangeSyncBindings ??= [];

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
            RebuildRangeSyncBindingRows();
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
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
            new(step, OnRowChanged, this);

        private void OnRowChanged()
        {
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            _changed();
        }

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
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            _changed();
            RaiseLimitState();
            UpdateHint();
            this.RaisePropertyChanged(nameof(Steps));
        }

        /// <summary>步序号重排 1..N（PLC H 区按序号定位，跳号会让后续步写错基址）</summary>
        private void Renumber()
        {
            // 步序序号即 H 区地址：重排后把范围同步绑定的步号跟随到同一模型
            List<(PressureRangeSyncBinding Binding, ServoPressStep? Model)> bindingModels = _section.RangeSyncBindings
                .Select(b => (b, Steps.FirstOrDefault(r => r.StepSortNumber == b.StepNumber)?.Model))
                .ToList();

            for (int i = 0; i < Steps.Count; i++)
            {
                Steps[i].Model.StepSortNumber = i + 1;
                Steps[i].RefreshDisplay();
            }

            foreach ((PressureRangeSyncBinding binding, ServoPressStep? model) in bindingModels)
            {
                if (model is not null)
                {
                    binding.StepNumber = model.StepSortNumber;
                }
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
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
        }

        // ===== 步序压力范围 ↔ 数据链输出范围同步（全部显式维护，不自动绑定） =====

        private void RebuildRangeSyncBindingRows()
        {
            RangeSyncBindingRows.Clear();
            foreach (PressureRangeSyncBinding binding in _section.RangeSyncBindings)
            {
                RangeSyncBindingRows.Add(CreateRangeSyncBindingRow(binding));
            }
        }

        private RangeSyncBindingRowViewModel CreateRangeSyncBindingRow(PressureRangeSyncBinding binding) =>
            new(binding, OnRangeSyncBindingChanged, RemoveRangeSyncBinding);

        private void OnRangeSyncBindingChanged()
        {
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            _changed();
        }

        private void RefreshRangeSyncBindingOptions()
        {
            IReadOnlyList<RangeSyncOutputOption> outputs = BuildRangeSyncOutputOptions();
            IReadOnlyList<RangeSyncStepOption> steps = BuildRangeSyncStepOptions();
            foreach (RangeSyncBindingRowViewModel row in RangeSyncBindingRows)
            {
                row.UpdateOptions(outputs, steps);
            }
        }

        private IReadOnlyList<RangeSyncOutputOption> BuildRangeSyncOutputOptions()
        {
            List<RangeSyncOutputOption> options = [];
            if (_dataGraph is not null)
            {
                foreach (GraphNode node in _dataGraph.Nodes.Where(n => n.Kind == NodeKind.Output && IsPressureScalarOutput(_dataGraph, n)))
                {
                    options.Add(new RangeSyncOutputOption(node.Id, string.IsNullOrWhiteSpace(node.Name) ? node.Id : node.Name));
                }
            }

            // 当前绑定指向的节点缺失/未加载数据链时仍保留选项，避免下拉框选中值被清空
            foreach (PressureRangeSyncBinding binding in _section.RangeSyncBindings)
            {
                if (string.IsNullOrWhiteSpace(binding.OutputNodeId)
                    || options.Any(o => string.Equals(o.Id, binding.OutputNodeId, StringComparison.Ordinal)))
                {
                    continue;
                }

                GraphNode? node = _dataGraph?.Nodes.FirstOrDefault(n =>
                    n.Kind == NodeKind.Output && string.Equals(n.Id, binding.OutputNodeId, StringComparison.Ordinal));
                string label = node is null ? $"（输出节点缺失：{binding.OutputNodeId}）" : node.Name;
                options.Add(new RangeSyncOutputOption(binding.OutputNodeId, label));
            }

            return options;
        }

        private IReadOnlyList<RangeSyncStepOption> BuildRangeSyncStepOptions()
        {
            List<RangeSyncStepOption> options = [];
            foreach (ServoPressStepRowViewModel row in Steps.OrderBy(r => r.Model.StepSortNumber))
            {
                int number = row.Model.StepSortNumber;
                string label = $"#{number} {row.Model.EnsureName(number)}";
                if (row.Model.StepInstructioMode == (int)ServoStepInstructionMode.Disable)
                {
                    label += "（未启用）";
                }
                options.Add(new RangeSyncStepOption(number, label));
            }

            foreach (PressureRangeSyncBinding binding in _section.RangeSyncBindings)
            {
                if (binding.StepNumber >= 1 && options.Any(o => o.StepNumber == binding.StepNumber))
                {
                    continue;
                }
                options.Add(new RangeSyncStepOption(binding.StepNumber, $"（步序 {binding.StepNumber} 不存在）"));
            }

            return options;
        }

        private static bool IsPressureScalarOutput(ProcessingGraphDefinition graph, GraphNode output)
        {
            HashSet<string> pressureSources = graph.Nodes
                .Where(n => n.Kind == NodeKind.Source
                    && n.InputKey is ServoPressDataChainDefaults.MaxPressureKey or ServoPressDataChainDefaults.FinalPressureKey)
                .Select(n => n.Id)
                .ToHashSet(StringComparer.Ordinal);
            HashSet<string> visited = [];
            Stack<string> pending = new(output.InputIds);
            while (pending.Count > 0)
            {
                string id = pending.Pop();
                if (!visited.Add(id))
                {
                    continue;
                }
                if (pressureSources.Contains(id))
                {
                    return true;
                }
                if (graph.Nodes.FirstOrDefault(n => n.Id == id) is { } upstream)
                {
                    foreach (string inputId in upstream.InputIds)
                    {
                        pending.Push(inputId);
                    }
                }
            }
            return false;
        }

        private void AddRangeSyncBinding()
        {
            if (_dataGraph is null)
            {
                Hint = "尚未加载数据链，无法添加范围同步绑定";
                return;
            }

            List<RangeSyncOutputOption> outputs = [.. BuildRangeSyncOutputOptions()
                .Where(o => _dataGraph.Nodes.Any(n =>
                    n.Kind == NodeKind.Output && string.Equals(n.Id, o.Id, StringComparison.Ordinal)))];
            if (outputs.Count == 0)
            {
                Hint = "数据链中没有可绑定的压力输出节点（需连接到“最大压力”或“最后压力”源），请先在“数据链”页添加输出项";
                return;
            }

            List<ServoPressStepRowViewModel> activeSteps =
                [.. Steps.Where(r => r.Model.StepInstructioMode != (int)ServoStepInstructionMode.Disable).OrderBy(r => r.Model.StepSortNumber)];
            if (activeSteps.Count == 0)
            {
                Hint = "请先添加启用步序，再配置范围同步绑定";
                return;
            }

            RangeSyncOutputOption output = outputs.FirstOrDefault(o =>
                !_section.RangeSyncBindings.Any(b => string.Equals(b.OutputNodeId, o.Id, StringComparison.Ordinal)))
                ?? outputs[0];
            ServoPressStepRowViewModel stepRow = activeSteps.LastOrDefault(r =>
                    r.Model.HasPressureJudge && !_section.RangeSyncBindings.Any(b => b.StepNumber == r.Model.StepSortNumber))
                ?? activeSteps.LastOrDefault(r => r.Model.HasPressureJudge)
                ?? activeSteps.LastOrDefault(r => !_section.RangeSyncBindings.Any(b => b.StepNumber == r.Model.StepSortNumber))
                ?? activeSteps[^1];

            PressureRangeSyncBinding binding = new()
            {
                OutputNodeId = output.Id,
                StepNumber = stepRow.Model.StepSortNumber,
                Target = PressureRangeSyncBinding.TargetMaxPressure
            };
            _section.RangeSyncBindings.Add(binding);
            RangeSyncBindingRows.Add(CreateRangeSyncBindingRow(binding));
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            _changed();
        }

        private void RemoveRangeSyncBinding(RangeSyncBindingRowViewModel row)
        {
            _section.RangeSyncBindings.Remove(row.Binding);
            RangeSyncBindingRows.Remove(row);
            RefreshRangeSyncBindingOptions();
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            _changed();
        }

        private GraphNode? FindBoundOutputNode(string outputNodeId) =>
            _dataGraph?.Nodes.FirstOrDefault(n =>
                n.Kind == NodeKind.Output && string.Equals(n.Id, outputNodeId, StringComparison.Ordinal));

        private List<PressureRangeSyncBinding> FindBindingsForStep(int stepNumber) =>
            [.. _section.RangeSyncBindings.Where(b => b.StepNumber == stepNumber)];

        internal (bool Ok, string Message) SyncStepToGraph(ServoPressStep step)
        {
            List<PressureRangeSyncBinding> bindings = FindBindingsForStep(step.StepSortNumber);
            if (bindings.Count == 0)
            {
                return (false, $"步序 {step.StepSortNumber} 尚未绑定数据链输出，请先在“范围同步”中点击“添加绑定”显式选择");
            }

            int okCount = 0;
            List<string> synced = [];
            List<string> failed = [];
            foreach (PressureRangeSyncBinding binding in bindings)
            {
                (bool ok, string message) = SyncBindingToGraph(binding, step);
                if (ok)
                {
                    okCount++;
                    synced.Add(message);
                }
                else
                {
                    failed.Add(message);
                }
            }

            if (okCount > 0)
            {
                _graphChanged?.Invoke();
                _changed();
            }
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            if (okCount == 0)
            {
                return (false, string.Join("；", failed));
            }

            string result = "已同步到数据链输出：" + string.Join("；", synced);
            return (true, failed.Count > 0 ? result + "；失败：" + string.Join("；", failed) : result);
        }

        internal (bool Ok, string Message) SyncGraphToStep(ServoPressStep step)
        {
            List<PressureRangeSyncBinding> bindings = FindBindingsForStep(step.StepSortNumber);
            if (bindings.Count == 0)
            {
                return (false, $"步序 {step.StepSortNumber} 尚未绑定数据链输出，请先在“范围同步”中点击“添加绑定”显式选择");
            }

            (bool ok, string message) = ApplyBindingToStep(bindings[0], step);
            if (ok)
            {
                _changed();
            }
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            return (ok, message);
        }

        private (bool Ok, string Message) SyncBindingToGraph(PressureRangeSyncBinding binding, ServoPressStep step)
        {
            GraphNode? node = FindBoundOutputNode(binding.OutputNodeId);
            if (node is null)
            {
                return (false, $"绑定的数据链输出节点缺失（{binding.OutputNodeId}），请重新选择绑定");
            }

            node.JudgeRange = $"[{step.StepPressureMin},{step.StepPressureMax}]";
            return (true, $"“{node.Name}”：{node.JudgeRange} kg");
        }

        private (bool Ok, string Message) ApplyBindingToStep(PressureRangeSyncBinding binding, ServoPressStep step)
        {
            GraphNode? node = FindBoundOutputNode(binding.OutputNodeId);
            if (node is null)
            {
                return (false, $"绑定的数据链输出节点缺失（{binding.OutputNodeId}），请重新选择绑定");
            }

            RangeCollection range = RangeCollection.Parse(node.JudgeRange);
            if (range.IsEmpty)
            {
                return (false, $"数据链输出“{node.Name}”尚未设置判定范围");
            }

            int min = ServoPressUnitConverter.ToPressIntegerKg(range.Segments.Min(s => s.Low));
            int max = ServoPressUnitConverter.ToPressIntegerKg(range.Segments.Max(s => s.High));
            step.StepPressureMin = min;
            step.StepPressureMax = max;
            foreach (ServoPressStepRowViewModel row in Steps.Where(r => ReferenceEquals(r.Model, step)))
            {
                row.RefreshDisplay();
            }
            return (true, $"已从数据链“{node.Name}”同步到步序 {step.StepSortNumber}：{min} ~ {max} kg");
        }

        private void SyncAllStepToGraph()
        {
            if (_section.RangeSyncBindings.Count == 0)
            {
                Hint = "尚未配置范围同步绑定：请先点击“添加绑定”显式选择数据链输出节点与步序";
                return;
            }

            int ok = 0;
            List<string> fail = [];
            foreach (PressureRangeSyncBinding binding in _section.RangeSyncBindings)
            {
                ServoPressStep? step = Steps.FirstOrDefault(r => r.StepSortNumber == binding.StepNumber)?.Model;
                if (step is null)
                {
                    fail.Add($"步序 {binding.StepNumber} 不存在");
                    continue;
                }
                (bool success, string message) = SyncBindingToGraph(binding, step);
                if (success) ok++; else fail.Add(message);
            }
            if (ok > 0)
            {
                _graphChanged?.Invoke();
                _changed();
            }
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            Hint = $"一键同步（压机→软件）：成功 {ok} 项" + (fail.Count > 0 ? $"；失败 {fail.Count} 项：{string.Join("；", fail)}" : "");
        }

        private void SyncAllGraphToStep()
        {
            if (_section.RangeSyncBindings.Count == 0)
            {
                Hint = "尚未配置范围同步绑定：请先点击“添加绑定”显式选择数据链输出节点与步序";
                return;
            }

            int ok = 0;
            List<string> fail = [];
            foreach (PressureRangeSyncBinding binding in _section.RangeSyncBindings)
            {
                ServoPressStep? step = Steps.FirstOrDefault(r => r.StepSortNumber == binding.StepNumber)?.Model;
                if (step is null)
                {
                    fail.Add($"步序 {binding.StepNumber} 不存在");
                    continue;
                }
                (bool success, string message) = ApplyBindingToStep(binding, step);
                if (success) ok++; else fail.Add(message);
            }
            if (ok > 0)
            {
                _changed();
            }
            RefreshRangeSyncSummary();
            RefreshRowSyncState();
            Hint = $"一键同步（软件→压机）：成功 {ok} 项" + (fail.Count > 0 ? $"；失败 {fail.Count} 项：{string.Join("；", fail)}" : "");
        }

        private void RefreshRangeSyncSummary()
        {
            if (_section.RangeSyncBindings.Count == 0)
            {
                RangeSyncSummary = "范围同步：未配置绑定（不会自动绑定；请点击“添加绑定”显式选择数据链输出节点、步序与目标输入源）";
                return;
            }

            List<string> parts = [];
            foreach (PressureRangeSyncBinding b in _section.RangeSyncBindings)
            {
                string nodeName = _dataGraph?.Nodes.FirstOrDefault(n => n.Id == b.OutputNodeId)?.Name ?? "（输出节点缺失）";
                string stepText = Steps.Any(r => r.StepSortNumber == b.StepNumber)
                    ? $"步序 {b.StepNumber}"
                    : $"步序 {b.StepNumber}（不存在）";
                string targetText = b.Target == PressureRangeSyncBinding.TargetFinalPressure ? "最后压力" : "最大压力";
                parts.Add($"{nodeName} ↔ {stepText}（{targetText}）");
            }
            RangeSyncSummary = "范围同步（压机侧优先，压机 OK 才使用数据链范围）：" + string.Join("；", parts) + "。压机步序上下限与数据链范围不一致会影响结果，请使用同步按钮保持一致。";
        }

        private void RefreshRowSyncState()
        {
            foreach (ServoPressStepRowViewModel row in Steps)
            {
                row.RefreshRangeSyncState();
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
        private readonly ServoPressProfileSectionEditorViewModel? _owner;
        private readonly ObservableCollection<string> _completionOptions;
        private string _rangeSyncMessage = string.Empty;

        /// <param name="model">被代理的步序模型</param>
        /// <param name="changed">变更回调（编辑器标脏）</param>
        /// <param name="owner">所属档案段编辑器（范围同步用；可空）</param>
        public ServoPressStepRowViewModel(ServoPressStep model, Action changed, ServoPressProfileSectionEditorViewModel? owner = null)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _changed = changed ?? (() => { });
            _owner = owner;

            // 完成条件第 3 项在压力下读「时间到达」、在速度下读「压力到达」：
            // 只原地 Replace 该项、不换集合实例，避免 WPF 重挂 ItemsSource 把 SelectedIndex 洗掉
            _completionOptions = [.. BuildOptions<ServoStepCompletionCondition>()];
            ApplyCompletionOptionText();

            SyncStepToGraphCommand = ReactiveCommand.Create(SyncStepToGraph);
            SyncGraphToStepCommand = ReactiveCommand.Create(SyncGraphToStep);

            if (owner is not null)
            {
                ServoPressUnitContext.Changed += OnUnitContextChanged;
            }
        }

        /// <summary>创建弹窗用工作副本（共享同一范围同步 owner；取消回滚由窗口负责）。</summary>
        public ServoPressStepRowViewModel CreateWorkingCopy(Action changed) =>
            new(Model.Clone(), changed, _owner);

        /// <summary>压力显示单位名（kg/N/自定义）</summary>
        public string PressureUnitName => ServoPressUnitContext.Current.UnitName;

        /// <summary>压力单位提示（基准 kg + 当前显示单位 + 压机整数 kg 取整说明）</summary>
        public string PressureUnitHint => $"压力按当前显示单位 {PressureUnitName} 输入；压机侧按整数 kg 存储/判定（步序上下限会下发压机，软件优先采信压机结果）";

        /// <summary>判定范围提示（常显，非悬停 Tooltip）</summary>
        public string JudgeSyncHint => "本步压力/位置上下限会下发压机，由压机侧直接判定；软件结果优先采信压机侧结果，只有压机侧 OK 后才使用数据链设置的范围进行软件判定。两处范围不一致时压机侧 NG 优先；首次同步前请在档案步序页“范围同步”中显式添加数据链输出与步序的绑定，再用下方同步按钮保持一致。";

        /// <summary>最近一次范围同步结果/原因</summary>
        public string RangeSyncMessage
        {
            get => _rangeSyncMessage;
            private set => this.RaiseAndSetIfChanged(ref _rangeSyncMessage, value);
        }

        /// <summary>同步本步压力范围到数据链输出（压机→软件）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SyncStepToGraphCommand { get; }

        /// <summary>从数据链输出同步压力范围到本步（软件→压机）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SyncGraphToStepCommand { get; }

        private void SyncStepToGraph()
        {
            (bool ok, string message) = _owner?.SyncStepToGraph(Model) ?? (false, "档案编辑器未就绪");
            RangeSyncMessage = message;
            RefreshDisplay();
        }

        private void SyncGraphToStep()
        {
            (bool ok, string message) = _owner?.SyncGraphToStep(Model) ?? (false, "档案编辑器未就绪");
            RangeSyncMessage = message;
            RefreshDisplay();
        }

        internal void RefreshRangeSyncState()
        {
            // 仅用于触发绑定刷新；具体同步结果在点击后展示
            this.RaisePropertyChanged(nameof(PressureUnitName));
            this.RaisePropertyChanged(nameof(PressureUnitHint));
        }

        private void OnUnitContextChanged(object? sender, EventArgs e)
        {
            this.RaisePropertyChanged(nameof(StepTargetPressure));
            this.RaisePropertyChanged(nameof(StepPressureMin));
            this.RaisePropertyChanged(nameof(StepPressureMax));
            this.RaisePropertyChanged(nameof(PressureUnitName));
            this.RaisePropertyChanged(nameof(PressureUnitHint));
            this.RaisePropertyChanged(nameof(TargetPressureText));
            this.RaisePropertyChanged(nameof(PressureRangeText));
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

        /// <summary>目标位置（mm；寄存器 0.01mm 定点）</summary>
        public double StepTargetPositionMm
        {
            get => Model.StepTargetPositios / 100.0;
            set => Set(
                (int)Math.Round(value * 100.0),
                Model.StepTargetPositios,
                v => Model.StepTargetPositios = v);
        }

        /// <summary>速度/速度限制/回退速度（mm/s；寄存器 0.1mm/s）</summary>
        public double StepSpeedLimit
        {
            get => Model.StepSpeedLimit / 10.0;
            set
            {
                int raw = Math.Clamp((int)Math.Round(value * 10.0), 1, 65535);
                Set(raw, Model.StepSpeedLimit, v => Model.StepSpeedLimit = v);
            }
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

        /// <summary>目标压力（当前显示单位；模型存整数 kg）</summary>
        public double StepTargetPressure
        {
            get => ServoPressUnitContext.Current.FromKg(Model.StepTargetPressure);
            set
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(ServoPressUnitContext.Current.ToKg(value));
                Set(kg, Model.StepTargetPressure, v => Model.StepTargetPressure = v);
            }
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

        /// <summary>判定位置下限（mm；寄存器 0.01mm）</summary>
        public double StepPositionMinMm
        {
            get => Model.StepPositiosMin / 100.0;
            set => Set((int)Math.Round(value * 100.0), Model.StepPositiosMin, v => Model.StepPositiosMin = v);
        }

        /// <summary>判定位置上限（mm；寄存器 0.01mm；默认 9999.99 = 不限）</summary>
        public double StepPositionMaxMm
        {
            get => Model.StepPositiosMax / 100.0;
            set => Set((int)Math.Round(value * 100.0), Model.StepPositiosMax, v => Model.StepPositiosMax = v);
        }

        /// <summary>判定压力下限（当前显示单位；模型存整数 kg）</summary>
        public double StepPressureMin
        {
            get => ServoPressUnitContext.Current.FromKg(Model.StepPressureMin);
            set
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(ServoPressUnitContext.Current.ToKg(value));
                Set(kg, Model.StepPressureMin, v => Model.StepPressureMin = v);
            }
        }

        /// <summary>判定压力上限（当前显示单位；模型存整数 kg）</summary>
        public double StepPressureMax
        {
            get => ServoPressUnitContext.Current.FromKg(Model.StepPressureMax);
            set
            {
                int kg = ServoPressUnitConverter.ToPressIntegerKg(ServoPressUnitContext.Current.ToKg(value));
                Set(kg, Model.StepPressureMax, v => Model.StepPressureMax = v);
            }
        }

        // ===== 只读显示列（列表用；编辑后由 RefreshDisplay 统一刷新） =====

        /// <summary>指令模式显示文字</summary>
        public string ModeText => ((ServoStepInstructionMode)Model.StepInstructioMode).ToDisplayText();

        /// <summary>触发条件显示文字</summary>
        public string TriggerText => ((ServoStepTriggerCondition)Model.StepTriggerConditions).ToDisplayText();

        /// <summary>完成条件显示文字</summary>
        public string CompletionText => ((ServoStepCompletionCondition)Model.StepCompletionConditions).ToDisplayText();

        /// <summary>目标位置显示（mm）</summary>
        public string TargetPositionText => (Model.StepTargetPositios / 100.0).ToString("0.00");

        /// <summary>目标压力显示（当前显示单位）</summary>
        public string TargetPressureText => $"{ServoPressUnitContext.Current.FormatPressKg(Model.StepTargetPressure)} {PressureUnitName}";

        /// <summary>保压/等待时间显示</summary>
        public string TimeText =>
            $"{Model.StepTimeHours:00}:{Model.StepTimeMinutes:00}:{Model.StepTimeSeconds:00}.{Model.StepTimeMilliseconds:000}";

        /// <summary>判定位置区间显示（mm）</summary>
        public string PositionRangeText =>
            Model.HasPositionJudge
                ? $"{Model.StepPositiosMin / 100.0:0.00} ~ {Model.StepPositiosMax / 100.00:0.00}"
                : "—";

        /// <summary>判定压力区间显示（当前显示单位）</summary>
        public string PressureRangeText =>
            Model.HasPressureJudge
                ? $"{ServoPressUnitContext.Current.FormatPressKg(Model.StepPressureMin)} ~ {ServoPressUnitContext.Current.FormatPressKg(Model.StepPressureMax)} {PressureUnitName}"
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
            this.RaisePropertyChanged(nameof(StepTargetPressure));
            this.RaisePropertyChanged(nameof(StepPressureMin));
            this.RaisePropertyChanged(nameof(StepPressureMax));
            this.RaisePropertyChanged(nameof(PressureUnitName));
            this.RaisePropertyChanged(nameof(PressureUnitHint));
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

    /// <summary>范围同步可选的数据链输出节点。</summary>
    public sealed record RangeSyncOutputOption(string Id, string Label);

    /// <summary>范围同步可选的活动步序。</summary>
    public sealed record RangeSyncStepOption(int StepNumber, string Label);

    /// <summary>范围同步绑定的目标输入源选项。</summary>
    public sealed record RangeSyncTargetOption(string Value, string Label);

    /// <summary>
    /// 范围同步绑定行代理：显式维护“数据链输出节点 ↔ 步序 ↔ 目标输入源”，
    /// 增删改均直接回写 <see cref="ServoPressProfileSection.RangeSyncBindings"/>，不做任何自动绑定。
    /// </summary>
    public sealed class RangeSyncBindingRowViewModel : ViewModelBase
    {
        private readonly Action _changed;
        private readonly Action<RangeSyncBindingRowViewModel> _remove;
        private IReadOnlyList<RangeSyncOutputOption> _outputOptions = [];
        private IReadOnlyList<RangeSyncStepOption> _stepOptions = [];

        public RangeSyncBindingRowViewModel(
            PressureRangeSyncBinding binding,
            Action changed,
            Action<RangeSyncBindingRowViewModel> remove)
        {
            Binding = binding ?? throw new ArgumentNullException(nameof(binding));
            _changed = changed ?? (() => { });
            _remove = remove ?? (_ => { });
            RemoveCommand = ReactiveCommand.Create(() => _remove(this));
            TargetOptions =
            [
                new RangeSyncTargetOption(PressureRangeSyncBinding.TargetMaxPressure, "最大压力"),
                new RangeSyncTargetOption(PressureRangeSyncBinding.TargetFinalPressure, "最后压力"),
            ];
        }

        internal PressureRangeSyncBinding Binding { get; }

        /// <summary>可选的数据链输出节点（含缺失节点的占位选项）</summary>
        public IReadOnlyList<RangeSyncOutputOption> OutputOptions
        {
            get => _outputOptions;
            private set => this.RaiseAndSetIfChanged(ref _outputOptions, value);
        }

        /// <summary>可选的步序（含不存在步序的占位选项）</summary>
        public IReadOnlyList<RangeSyncStepOption> StepOptions
        {
            get => _stepOptions;
            private set => this.RaiseAndSetIfChanged(ref _stepOptions, value);
        }

        /// <summary>目标输入源选项</summary>
        public IReadOnlyList<RangeSyncTargetOption> TargetOptions { get; }

        /// <summary>绑定的数据链输出节点 Id</summary>
        public string OutputNodeId
        {
            get => Binding.OutputNodeId;
            set
            {
                string next = value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(next) || string.Equals(Binding.OutputNodeId, next, StringComparison.Ordinal))
                {
                    return;
                }
                Binding.OutputNodeId = next;
                this.RaisePropertyChanged();
                _changed();
            }
        }

        /// <summary>绑定的步序序号（1..64）；忽略下拉刷新时的空值回写</summary>
        public int? StepNumber
        {
            get => Binding.StepNumber;
            set
            {
                if (value is not int number || number <= 0 || Binding.StepNumber == number)
                {
                    return;
                }
                Binding.StepNumber = number;
                this.RaisePropertyChanged();
                _changed();
            }
        }

        /// <summary>绑定的目标输入源：MaxPressure / FinalPressure</summary>
        public string Target
        {
            get => Binding.Target;
            set
            {
                string next = value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(next) || string.Equals(Binding.Target, next, StringComparison.Ordinal))
                {
                    return;
                }
                Binding.Target = next;
                this.RaisePropertyChanged();
                _changed();
            }
        }

        /// <summary>移除本条显式绑定</summary>
        public ReactiveCommand<RxVoid, RxVoid> RemoveCommand { get; }

        internal void UpdateOptions(IReadOnlyList<RangeSyncOutputOption> outputs, IReadOnlyList<RangeSyncStepOption> steps)
        {
            OutputOptions = outputs;
            StepOptions = steps;
            this.RaisePropertyChanged(nameof(OutputNodeId));
            this.RaisePropertyChanged(nameof(StepNumber));
            this.RaisePropertyChanged(nameof(Target));
        }
    }
}

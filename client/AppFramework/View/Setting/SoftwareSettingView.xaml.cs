using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// SoftwareSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class SoftwareSettingView : IViewFor<SoftwareSettingViewModel>
    {
        private SoftwareSettingViewModel? _viewModel;
        public SoftwareSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as SoftwareSettingViewModel; }

        public SoftwareSettingView(SoftwareSettingViewModel softwareSettingViewModel)
        {
            InitializeComponent();
            ViewModel = softwareSettingViewModel;

            // G8-5：只迁根 DataContext 作用域的平铺绑定到 WhenActivated（本页为“只迁安全子集、风险项就地保留”的部分迁移页）。
            // 有意保留在 XAML（高风险）：主题/语言各 ComboBox+ListBox 的 SelectedValue/SelectedValuePath（SelectedValue 路径风险）、
            // 三组枚举 RadioButton 互斥（CloseEvent/MessageChannel/AutoCleanupMode via EnumEqualsToBooleanConverter + ConverterParameter）与其资源、各 x:Static 标签。
            this.WhenActivated(disposables =>
            {
                // 界面外观：字号（NumericUpDown.Value 与 Slider.Value 均为 double、FontSizePercentage double → 直接双向）+ 动画开关
                this.Bind(ViewModel, vm => vm.FontSizePercentage, view => view.FontSizeUpDown.Value).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.FontSizePercentage, view => view.FontSizeSlider.Value).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EnableAnimations, view => view.EnableAnimationsSwitch.IsChecked).DisposeWith(disposables);

                // 常用设置-启动与退出 / 操作解锁：开机自启 / 两个解锁弹窗开关 / 免弹宽限秒数（int ↔ double 带转换）
                this.Bind(ViewModel, vm => vm.IsAutoStart, view => view.IsAutoStartSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EnableUnlockDialogOnAlarm, view => view.EnableUnlockDialogOnAlarmSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EnableUnlockDialogOnOperation, view => view.EnableUnlockDialogOnOperationSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.OperationUnlockGraceSeconds, view => view.OperationUnlockGraceSecondsUpDown.Value,
                    v => (double)v, v => (int)v).DisposeWith(disposables);

                // 常用设置-文件与存储 + 高级设置-日志与磁盘：保存/数据库路径（只读回显 → OneWayBind）+ 选夹命令 +
                // 实时存盘开关 + 日志条数/磁盘阈值（int↔double）
                this.OneWayBind(ViewModel, vm => vm.SaveFilePath, view => view.SaveFilePathTextBox.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SelectFolderCommand, view => view.SelectFolderButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HistoryDatabasePath, view => view.HistoryDatabasePathTextBox.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SelectDatabaseFolderCommand, view => view.SelectDatabaseFolderButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EnableRealtimeSave, view => view.EnableRealtimeSaveSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.MaxLogEntries, view => view.MaxLogEntriesUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.DiskWarningThresholdMB, view => view.DiskWarningThresholdUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);

                // 高级设置-工程参数：Python 路径（只读回显）+ 选择/自动检测命令 + 检测按钮状态双向 + 校正天数/待机轮询间隔（int↔double）
                this.OneWayBind(ViewModel, vm => vm.PythonPath, view => view.PythonPathTextBox.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SelectPythonPathCommand, view => view.SelectPythonPathButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AutoDetectPythonCommand, view => view.AutoDetectPythonButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.PythonDetectButtonState, view => view.AutoDetectPythonButton.SaveButtonState).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.CorrectionValidDays, view => view.CorrectionValidDaysUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.StandbyPollIntervalMs, view => view.StandbyPollIntervalUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);

                // 高级设置-数据保留与清理：历史/操作日志保留天数（int↔double）+ 自动清理开关；清理模式 RadioButton 属风险保留
                this.Bind(ViewModel, vm => vm.HistoryRetentionDays, view => view.HistoryRetentionDaysUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.OperationLogRetentionDays, view => view.OperationLogRetentionDaysUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EnableAutoCleanup, view => view.EnableAutoCleanupSwitch.IsChecked).DisposeWith(disposables);

                // 高级设置-重测限制：开关 + 次数/小时（int↔double）；限制模式 RadioButton 属风险保留
                this.Bind(ViewModel, vm => vm.EnableRetestLimit, view => view.EnableRetestLimitSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.RetestLimitCount, view => view.RetestLimitCountUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.RetestLimitHours, view => view.RetestLimitHoursUpDown.Value, v => (double)v, v => (int)v).DisposeWith(disposables);
            });
        }
    }
}

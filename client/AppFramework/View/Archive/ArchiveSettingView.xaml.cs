using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.ViewModels.Archive;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// ArchiveSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class ArchiveSettingView : IViewFor<ArchiveSettingViewModel>
    {
        private ArchiveSettingViewModel? _viewModel;
        public ArchiveSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ArchiveSettingViewModel; }

        public ArchiveSettingView(ArchiveSettingViewModel archiveSettingViewModel)
        {
            InitializeComponent();
            ViewModel = archiveSettingViewModel;

            // G8-5：把根 DataContext 作用域中可安全强类型化的部分迁到 WhenActivated（本页为“只迁安全子集、风险项就地保留”的部分迁移页）。
            // 有意保留在 XAML（高风险/非根作用域）：筛选与新建两处 hc:ComboBox 的 SelectedValue/SelectedValuePath（SelectedValue 路径风险，同 SoftwareSetting 规避）、
            // GraphEditorView 的 DataContext={Binding GraphEditor}（嵌套子 VM 装配）、DataGridTextColumn 列绑定、空态图标 Style 内 RelativeSource DataTrigger、
            // 各 hc:InfoElement.Placeholder 与 Content/ToolTip 的 x:Static LanguageManager、字号 x:Static。
            this.WhenActivated(disposables =>
            {
                // 工具栏命令（IconButtonControl.Command）
                this.BindCommand(ViewModel, vm => vm.NewCommand, view => view.NewButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.EditCommand, view => view.EditButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DuplicateCommand, view => view.DuplicateButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DeleteCommand, view => view.DeleteButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ImportCommand, view => view.ImportButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ExportCommand, view => view.ExportButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.RefreshCommand, view => view.RefreshButton).DisposeWith(disposables);

                // 权限驱动的按钮可用性（ObservableAsPropertyHelper<bool> 只读 → OneWayBind）
                this.OneWayBind(ViewModel, vm => vm.CanNew, view => view.NewButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanNew, view => view.DuplicateButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanDelete, view => view.DeleteButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanImport, view => view.ImportButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanExport, view => view.ExportButton.IsEnabled).DisposeWith(disposables);

                // 管理区显隐/命中（IsManagementVisible 由 IsEditing/IsCreating setter 联动通知）
                this.OneWayBind(ViewModel, vm => vm.IsManagementVisible, view => view.ManagementArea.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsManagementVisible, view => view.ManagementArea.IsHitTestVisible).DisposeWith(disposables);

                // 档案列表：筛选文本（平铺双向，UpdateSourceTrigger=PropertyChanged ↔ ReactiveUI 默认时序等价）
                this.Bind(ViewModel, vm => vm.NameFilterText, view => view.NameFilterTextBox.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ProfileView, view => view.ArchiveGrid.ItemsSource).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedItem, view => view.ArchiveGrid.SelectedItem).DisposeWith(disposables);

                // 空态遮罩（进入编辑时列表区已隐藏，此处仅管理区生效）
                this.OneWayBind(ViewModel, vm => vm.IsListEmpty, view => view.EmptyStatePanel.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.EmptyStateText, view => view.EmptyStateTextBlock.Text).DisposeWith(disposables);

                // 编辑区显隐/命中
                this.OneWayBind(ViewModel, vm => vm.IsEditing, view => view.EditArea.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsEditing, view => view.EditArea.IsHitTestVisible).DisposeWith(disposables);

                // 编辑区页签选中项（平铺双向）：VM 在装载档案时复位为 0，避免沿用上次的索引停在被隐藏的
                // 能力页签上（测试参数/数据链按模块能力显隐，隐藏项仍占住 SelectedIndex → 内容区空白）
                this.Bind(ViewModel, vm => vm.SelectedTabIndex, view => view.EditTabControl.SelectedIndex).DisposeWith(disposables);

                // Tab1 基本信息（档案名/描述平铺双向；模块名与时间戳为进入编辑时通知的只读计算属性）
                this.Bind(ViewModel, vm => vm.ProfileName, view => view.ProfileNameTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Description, view => view.DescriptionTextBox.Text).DisposeWith(disposables);
                // 序列号规则（全模块通用）：规则文本双绑，开关切换正则/通配符模式
                this.Bind(ViewModel, vm => vm.SerialNumberRule, view => view.SerialNumberRuleTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SerialNumberRuleRegexEnable, view => view.SerialNumberRuleRegexSwitch.IsChecked).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SerialNumberRuleModeText, view => view.SerialNumberRuleModeTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ModuleDisplayName, view => view.ModuleDisplayNameTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CreatedAtText, view => view.CreatedAtTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ModifiedAtText, view => view.ModifiedAtTextBlock.Text).DisposeWith(disposables);

                // 保存浮点精度：开关双向；位数 int ↔ NumericUpDown.Value(double?) 带转换双向（同 ConnectionSettingView 端口写法）
                this.Bind(ViewModel, vm => vm.SavedValueRoundingEnable, view => view.SavedValueRoundingSwitch.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SavedValueDecimalPlaces, view => view.SavedValueDecimalPlacesUpDown.Value,
                    value => (double)value, value => (int)value).DisposeWith(disposables);
                // 开关关闭时位数输入不可编辑（值仍保留，重新打开不需重填）
                this.OneWayBind(ViewModel, vm => vm.SavedValueRoundingEnable, view => view.SavedValueDecimalPlacesUpDown.IsEnabled).DisposeWith(disposables);
                // 标签与说明文案由 VM 提供（语言切换时重算，避免 XAML 内新增字符串绑定）
                this.OneWayBind(ViewModel, vm => vm.SavedValueRoundingTitle, view => view.SavedValueRoundingTitleLabel.Content).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SavedValueDecimalPlacesLabel, view => view.SavedValueDecimalPlacesLabelBlock.Text).DisposeWith(disposables);

                // Tab2 测试参数（模块段编辑器宿主；TabItem 显隐 + Content 对象绑定）
                this.OneWayBind(ViewModel, vm => vm.HasModuleSectionEditor, view => view.TestRunTabItem.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                // 段编辑器视图必须随 VM 重建，不能把 VM 直接赋给 Content：ContentPresenter 对同一隐式 DataTemplate
                // 的内容变更只替换 DataContext、复用模板根，而编辑器视图在 WhenActivated 里建立的绑定认的是首次装载的 VM。
                // 复用后果：切档案后仍显示上一档案的参数，编辑也写回旧 VM 的段实例（保存到新档案的内容不含这些修改），
                // 现场表现为「保存了但参数不生效」「打开档案2的内容和档案1一样」。
                // 这里按隐式 DataTemplate 显式实例化视图再挂 Content：Content 每次都换新元素，不依赖模板复用行为。
                this.WhenAnyValue(x => x.ViewModel!.SectionEditor, x => x.ViewModel!.SectionEditorViewType)
                    .Subscribe(_ => SectionEditorContent.Content = CreateSectionEditorView(ViewModel))
                    .DisposeWith(disposables);

                // Tab3 数据链（按需启用：模块声明数据源时可见；无图表检测需求模块隐藏）
                this.OneWayBind(ViewModel, vm => vm.HasDataGraph, view => view.GraphTabItem.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // 底部统一操作栏（SettingActionBar 自定义 DP：命令/权限为单向，ButtonState 显式双向）
                this.OneWayBind(ViewModel, vm => vm.BackCommand, view => view.ActionBar.BackCommand).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ResetCommand, view => view.ActionBar.ResetCommand).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SaveCommand, view => view.ActionBar.SaveCommand).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ButtonState, view => view.ActionBar.SaveButtonState).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsDirty, view => view.ActionBar.CanReset).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanSave, view => view.ActionBar.CanSave).DisposeWith(disposables);

                // 操作栏左侧档案名 / 未保存圆点 / 版本
                this.OneWayBind(ViewModel, vm => vm.ProfileName, view => view.TitleProfileNameTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsDirty, view => view.UnsavedMarkEllipse.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.VersionText, view => view.VersionTextBlock.Text).DisposeWith(disposables);

                // 新建区显隐/命中 + 名称/描述平铺双向 + 取消/确认命令
                this.OneWayBind(ViewModel, vm => vm.IsCreating, view => view.CreateArea.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsCreating, view => view.CreateArea.IsHitTestVisible).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.NewProfileName, view => view.NewProfileNameTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.NewProfileDescription, view => view.NewProfileDescriptionTextBox.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelCreateCommand, view => view.CancelCreateButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ConfirmCreateCommand, view => view.ConfirmCreateButton).DisposeWith(disposables);
            });
        }

        /// <summary>
        /// 为编辑器 VM 新建视图实例：优先按描述符声明的 ViewType 显式创建（不依赖资源字典模板查找），
        /// 缺失或创建失败时回退隐式 DataTemplate；任何视图创建异常都在页内降级提示，不冒泡为全局崩溃。
        /// 每次装载档案都产生全新视图，避免同类型内容切换时的模板根复用与陈旧绑定。
        /// </summary>
        private object? CreateSectionEditorView(ArchiveSettingViewModel? vm)
        {
            object? editor = vm?.SectionEditor;
            if (editor is null)
            {
                return null;
            }

            Exception? typedFailure = null;
            Type? viewType = vm?.SectionEditorViewType;
            if (viewType is not null)
            {
                try
                {
                    if (Activator.CreateInstance(viewType) is FrameworkElement typedView)
                    {
                        typedView.DataContext = editor;
                        return typedView;
                    }
                }
                catch (Exception ex)
                {
                    typedFailure = ex;
                    AppLogger.Error(
                        $"创建档案段编辑视图 {viewType.FullName} 失败，回退模板：{ex.Message}",
                        ex, "Archive", category: LogCategory.Data);
                }
            }

            try
            {
                if (TryFindResource(new DataTemplateKey(editor.GetType())) is DataTemplate template
                    && template.LoadContent() is FrameworkElement view)
                {
                    view.DataContext = editor;
                    return view;
                }
            }
            catch (Exception ex)
            {
                typedFailure ??= ex;
                AppLogger.Error(
                    $"按模板创建档案段编辑视图 {editor.GetType().FullName} 失败：{ex.Message}",
                    ex, "Archive", category: LogCategory.Data);
            }

            if (typedFailure is not null)
            {
                return new TextBlock
                {
                    Text = typedFailure.Message,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12)
                };
            }

            return editor;
        }

        /// <summary>档案表行头显示序号（参考历史记录页）</summary>
        private void ArchiveGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        }

        /// <summary>
        /// 双击档案行：直接进该档案的编辑区。
        /// 用隧道的 PreviewMouseLeftButtonDown + 自判 ClickCount，不用 DataGrid.MouseDoubleClick：
        /// 后者是 DataGrid 在 MouseDown 处理里补发的 bubbling 事件，行内单元格内容/行头先处理过就不再上抛，
        /// 表现为“有时双击没反应”（本仓 GraphEditorView 条目双击已记过同一个坑）。
        /// 不置 e.Handled：选中、滚轮、单元格内文本选取等原生行为全部保持原样。
        /// </summary>
        private void ArchiveGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2)
            {
                return;
            }

            // 只响应落在数据行上的双击；列头、行头以外的空白区不进编辑
            if (ItemsControl.ContainerFromElement(ArchiveGrid, e.OriginalSource as DependencyObject)
                    is not DataGridRow { Item: ArchiveListItemViewModel item })
            {
                return;
            }

            ViewModel?.EditProfile(item);
        }

        /// <summary>表格多选变更：把当前选中项回传 ViewModel（供多档案批量导出）</summary>
        private void ArchiveGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is System.Windows.Controls.DataGrid { ItemsSource: not null } grid)
            {
                ViewModel?.UpdateSelectedProfiles(
                    grid.SelectedItems.OfType<ArchiveListItemViewModel>().ToList());
            }
        }
    }
}

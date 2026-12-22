using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Entity.History;
using AppFramework.Resources.StyleManager;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using AppFramework.ViewModels.History;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.History
{
    /// <summary>
    /// RecordQueryView.xaml 的交互逻辑
    /// </summary>
    public partial class RecordQueryView : IViewFor<RecordQueryViewModel>
    {
        private const string OkMarkerColor = "#2ECC71";
        private const string NgMarkerColor = "#E74C3C";

        /// <summary>预览图单条曲线显示点数上限：屏幕像素宽约千级，超出部分抽稀显示（曲线数据页签仍为原始逐点数据）</summary>
        private const int PreviewCurveMaxPoints = 4000;

        private RecordQueryViewModel? _viewModel;
        private ScottPlotChartControl? _previewChart;

        public RecordQueryViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as RecordQueryViewModel; }

        public RecordQueryView(RecordQueryViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;
            // G8-5 R4 同族硬化（导出格式）：`ExportFormats` 为内联初始化且引用恒定的 List<string>（setter 存在但运行时从不重赋），
            // 走 OneWayBind 与 XAML 保留的 `SelectedItem="{Binding SelectedExportFormat}"`（TwoWay by default）在激活时序上会冲突：
            // XAML SelectedItem 先按 VM 的 "Csv" push 到 ComboBox，此时 ItemsSource 尚未到位；OneWayBind 在 WhenActivated
            // 才赋 ItemsSource，ComboBox 重建 Items 时反推 SelectedItem 回 VM（同 HomeView/DeviceDebugView 的空白回归机制）。
            // 按 R4 定线：get-only/引用恒定集合→ ctor 内直赋，不依赖视图激活时机。
            // （HistoryRecords 的 setter 会 RaiseAndSetIfChanged 且 `:381` 明确整体替换集合引用，仍保 OneWayBind。）
            ExportFormatComboBox.ItemsSource = viewModel.ExportFormats;
            // G8-5 保守子集（首批已提交）：仅迁无 canExecute / keystroke 即时回填 / 分页与预览事件耦合风险的纯等价绑定——
            // 结果列表 ItemsSource 与导出格式 ItemsSource 用 OneWayBind（沿用已迁页 object DP 的既定模式），
            // 两枚查询/导出按钮的 SaveButtonState 用 this.Bind（BackupView/VersionUpdateView 等既定模式）。
            // G8-5 高风险面续迁（R18 后，运行时回归环境可用）：新增 14 处——
            //   筛选 TextBox×4（string TwoWay、VM setter 中 RaiseAndSetIfChanged + FilterXxxItems 即时补全副作用，
            //   this.Bind 逐字等价于 WPF TwoWay(PropertyChanged)——ReactiveUI 对 TextBox.Text 的 WhenValueChanged
            //   经 DependencyPropertyDescriptor 监听、WPF TextBox 每击键刷新 Text DP 触发同一机制）；
            //   DataTimePicker×2（SelectedDateTime DP 为 DateTime?、BindsTwoWayByDefault， VM StartTime/EndTime 为 DateTime?，
            //   类型完全对齐、this.Bind 无转换需求）；
            //   hc:Pagination 的 MaxPageCount/DataCountPerPage（int→int 纯输出、OneWayBind，与 WPF 默认单向等价）；
            //   OverlayTransitionHost.IsOpen←IsPreviewOpen（bool DP 非-FrameworkPropertyMetadata 无 BindsTwoWayByDefault，
            //   原绑定即单向，同 RoleManagementView/UserManagementView 既定）；
            //   ClosePreviewCommand → BindCommand（该按钮无 IsEnabled 权限绑定，不触发命令与权限门控冲突、同 ErrorView 先例）；
            //   Thumb.Visibility/Preview.Title/Preview.Tabs/TotalCounts 均 OneWayBind（bool→Visibility lambda 同 HomeView 先例，
            //   string 嵌套路径同 DocumentsView 先例，IReadOnlyList<T>→object DP ItemsSource 同已迁页既定接受模式，
            //   int→string 显式 convertFunc v=>v.ToString() 避免依赖 WPF 默认转换器）。
            // 有意保留 XAML：
            //   命令按钮 Command+权限 IsEnabled（命令 ReactiveCommand.Create…(Execute…) 无 canExecute，
            //   权限走独立 ObservePermission OAPH；BindCommand 会用命令 CanExecute 覆盖 IsEnabled 造成权限门控回归，
            //   本仓库无 canExecute 重载先例）；
            //   ComboBox SelectedItem（SelectedExportFormat/Result/PageSize——object DP 装箱 null 风险，同 LoginSettingView 先例）；
            //   hc:Pagination.PageIndex（与 Pagination_PageUpdated 事件→GoToPageCommand 链路耦合，保留镜像写入）、
            //   Pagination.IsEnabled=CanQuery（权限 OAPH）；
            //   HistoryRecords.Count → Visibility × 多处（IntToVisibility(Reverse)Converter 共享资源、不在本轮 named 风险面）；
            //   ElementName=FilterToggleButton 的 LabeledField Visibility 绑定（非根作用域）；全部 x:Static。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.HistoryRecords, view => view.SearchDataGrid.ItemsSource).DisposeWith(disposables);
                // ExportFormats 已改到 ctor 直赋（R4 同族硬化），不再走 OneWayBind。
                this.Bind(ViewModel, vm => vm.QueryButtonState, view => view.SearchButton.SaveButtonState).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ExportButtonState, view => view.ExportButton.SaveButtonState).DisposeWith(disposables);

                this.Bind(ViewModel, vm => vm.SerialNumber, view => view.SerialNumberTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.WorkStationNumber, view => view.WorkStationNumberTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ArchiveName, view => view.ArchiveNameTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ResultLevel, view => view.ResultLevelTextBox.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.StartTime, view => view.StartTimePicker.SelectedDateTime).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EndTime, view => view.EndTimePicker.SelectedDateTime).DisposeWith(disposables);

                this.OneWayBind(ViewModel, vm => vm.TotalPages, view => view.PaginationControl.MaxPageCount).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.PageSize, view => view.PaginationControl.DataCountPerPage).DisposeWith(disposables);

                this.OneWayBind(ViewModel, vm => vm.TotalCounts, view => view.TotalCountsTextBlock.Text, v => v.ToString()).DisposeWith(disposables);

                this.OneWayBind(ViewModel, vm => vm.IsPreviewOpen, view => view.PreviewResizeSplitter.Visibility, v => v ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsPreviewOpen, view => view.PreviewPanelBorder.IsOpen).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ClosePreviewCommand, view => view.ClosePreviewButton).DisposeWith(disposables);
                // VM.Preview 为可空、但 ReactiveUI Expression<> 不支持 `?.`；OneWayBind 的链式 WhenAnyValue
                // 在运行时已自动处理中间为 null（不推送、待 Preview 非 null 时重新订阅后链）。
                // 下行仅编译期 CS8602 告警，行为中性。
#pragma warning disable CS8602
                this.OneWayBind(ViewModel, vm => vm.Preview.Title, view => view.PreviewTitleTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Preview.Tabs, view => view.PreviewTabControl.ItemsSource).DisposeWith(disposables);
#pragma warning restore CS8602
            });
            // 预览内容整体替换时重绘总览图表（图表未挂载时由模板 Loaded 触发）
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            // 行高/列头高已由 AntTable 的 AntDataGridBaseStyle 绑 FontSizeManager 自动跟随字号，
            // 不得再在 code-behind 赋本地值（会压住样式里的绑定）；
            // 这里只剩列宽重测：Width=Auto 的列在字号变化后不会自行重新测量，需 Star→Auto 翻转强制重算
            FontSizeManager.Instance.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(FontSizeManager.BodyFontSize))
                {
                    foreach (var column in SearchDataGrid.Columns)
                    {
                        column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                        column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
                    }
                }
            };
        }

        // 分页控件事件无命令化接口，保留 code-behind
        private void Pagination_PageUpdated(object sender, HandyControl.Data.FunctionEventArgs<int> e)
        {
            if (ViewModel is RecordQueryViewModel viewModel)
            {
                viewModel.GoToPageCommand.Execute(e.Info).Subscribe();
            }
        }

        // DataGrid 行号显示（跨页连续编号），WPF 无声明式替代，保留 code-behind
        private void DataGrid_LoadingRow(object sender, System.Windows.Controls.DataGridRowEventArgs e)
        {
            if (ViewModel is RecordQueryViewModel viewModel)
            {
                e.Row.Header = ((viewModel.PageIndex - 1) * viewModel.PageSize + e.Row.GetIndex() + 1).ToString();
            }
        }

        /// <summary>
        /// 处理超链接点击事件，打开对应的文件
        /// </summary>
        /// <param name="sender">事件源</param>
        /// <param name="e">事件参数</param>
        private void Hyperlink_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            try
            {
                if (e.OriginalSource is Hyperlink hyperlink && hyperlink.NavigateUri != null)
                {
                    Uri uri = hyperlink.NavigateUri;
                    string path = uri.LocalPath;

                    // 识别链接类型并分别处理
                    switch (uri.Scheme.ToLower())
                    {
                        case "file":
                            // 检查是文件还是文件夹
                            if (File.Exists(path))
                            {
                                // 打开文件
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = path,
                                    UseShellExecute = true,
                                    Verb = "open"
                                });
                            }
                            else if (Directory.Exists(path))
                            {
                                // 打开文件夹
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = path,
                                    UseShellExecute = true,
                                    Verb = "open"
                                });
                            }
                            else
                            {
                                // 路径不存在时的处理
                                AppMessage.Warning(string.Format(LanguageManager.Instance["RQV_PathNotFound"], path));
                            }
                            break;
                        case "http":
                            // 打开网页链接
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = uri.AbsoluteUri,
                                UseShellExecute = true,
                                Verb = "open"
                            });
                            break;
                        case "https":
                            // 打开网页链接
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = uri.AbsoluteUri,
                                UseShellExecute = true,
                                Verb = "open"
                            });
                            break;
                        default:
                            // 尝试使用系统默认程序打开其他类型的链接
                            try
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = uri.AbsoluteUri,
                                    UseShellExecute = true,
                                    Verb = "open"
                                });
                            }
                            catch
                            {
                                AppMessage.Warning(string.Format(LanguageManager.Instance["RQV_UnrecognizedUriScheme"], uri.Scheme));
                            }
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                AppMessage.Warning(string.Format(LanguageManager.Instance["RQV_OpenLinkFailed"], ex.Message));
            }
        }

        private void DataGrid_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            // 首次装载时把列宽归为 Auto（行高/列头高已由 AntDataGridBaseStyle 跟随字号，不在此处设置）
            if (sender is System.Windows.Controls.DataGrid dataGrid)
            {
                foreach (var column in dataGrid.Columns)
                {
                    column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
                }
            }
        }

        /// <summary>
        /// 双击记录行打开右侧预览（无持久化数据时由 ViewModel 提示）
        /// </summary>
        private void SearchDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ViewModel is RecordQueryViewModel viewModel
                && SearchDataGrid.SelectedItem is HistoryRecord record)
            {
                viewModel.OpenPreviewCommand.Execute(record).Subscribe();
            }
        }

        // ---- 预览总览图表桥 ----

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RecordQueryViewModel.Preview))
            {
                // 切换记录会整体替换 Preview.Tabs：ItemsSource 变更后 TabControl 选中项被清空（SelectedIndex=-1）导致内容空白，
                // 需在 ItemsSource 更新之后（Loaded 优先级）把选中恢复到首个「总览」页签
                Dispatcher.BeginInvoke(new Action(() => PreviewTabControl.SelectedIndex = 0),
                    System.Windows.Threading.DispatcherPriority.Loaded);
                RenderPreviewChart();
            }
        }

        private void PreviewOverview_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            if (sender is System.Windows.FrameworkElement root)
            {
                _previewChart = FindVisualChild<ScottPlotChartControl>(root);
                RenderPreviewChart();
            }
        }

        private void PreviewOverview_Unloaded(object sender, System.Windows.RoutedEventArgs e)
        {
            _previewChart = null;
        }

        /// <summary>
        /// 曲线显隐开关切换：按开关 Tag（曲线键=SourceName）切换图表内对应曲线的可见性
        /// </summary>
        private void PreviewCurveToggle_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (sender is ToggleButton { Tag: string curveKey } toggle && _previewChart is not null)
            {
                _previewChart.SetCurveVisible(curveKey, toggle.IsChecked == true);
            }
        }

        /// <summary>
        /// 渲染预览总览图表：曲线条目聚合绘制 + 测试项 Marker 标注
        /// </summary>
        private void RenderPreviewChart()
        {
            if (_previewChart is null || ViewModel?.Preview is not { } preview)
            {
                return;
            }

            PreviewTabViewModel? overview = preview.Tabs.FirstOrDefault(tab => tab.Kind == PreviewTabKind.Overview);
            if (overview is null)
            {
                return;
            }

            _previewChart.ClearCurves();
            _previewChart.ClearMarkers();

            foreach (PersistenceEntry entry in overview.Entries)
            {
                CurveData? curve = entry.Curve;
                if (curve is null || curve.IsEmpty)
                {
                    continue;
                }

                // 大数据量曲线抽稀显示：逐点绘制下渲染耗时随点数线性增长会阻塞 UI
                (double[] xs, double[] ys) = DownsampleForDisplay(curve.X, curve.Y, PreviewCurveMaxPoints);
                _previewChart.SetCurve(entry.SourceName, xs, ys, label: entry.SourceName);
            }

            foreach (TestItemResult item in overview.Items)
            {
                if (item.Marker is not { } marker)
                {
                    continue;
                }

                // 标点/文字显隐与颜色来自存档（数据链输出节点配置）：标点色空→自动 OK/NG；文字色空→跟随标点色
                string markerColor = string.IsNullOrWhiteSpace(item.MarkerColor)
                    ? (item.IsOk ? OkMarkerColor : NgMarkerColor)
                    : item.MarkerColor;
                string labelColor = string.IsNullOrWhiteSpace(item.MarkerLabelColor) ? markerColor : item.MarkerLabelColor;
                _previewChart.SetMarker(item.ItemName, marker.X, marker.Y, item.ItemName, markerColor, labelColor, item.MarkerShowLabel, item.MarkerVisible);
            }

            _previewChart.AutoAxis();
        }

        /// <summary>
        /// 显示用抽稀：点数超过上限时按等宽分桶保留每桶最小/最大两点（保峰值形态），
        /// 仅供图表显示使用（导出/曲线数据页签仍为原始数据）。
        /// </summary>
        private static (double[] Xs, double[] Ys) DownsampleForDisplay(double[] xs, double[] ys, int maxPoints)
        {
            if (xs.Length <= maxPoints || maxPoints < 4)
            {
                return (xs, ys);
            }

            int bucketCount = maxPoints / 2;
            double[] nx = new double[bucketCount * 2];
            double[] ny = new double[bucketCount * 2];
            int n = xs.Length;
            int outIndex = 0;
            for (int bucket = 0; bucket < bucketCount; bucket++)
            {
                int start = (int)((long)bucket * n / bucketCount);
                int end = (int)((long)(bucket + 1) * n / bucketCount);
                if (end <= start)
                {
                    end = start + 1;
                }

                int minIndex = start;
                int maxIndex = start;
                for (int i = start + 1; i < end; i++)
                {
                    if (ys[i] < ys[minIndex])
                    {
                        minIndex = i;
                    }

                    if (ys[i] > ys[maxIndex])
                    {
                        maxIndex = i;
                    }
                }

                if (minIndex > maxIndex)
                {
                    (minIndex, maxIndex) = (maxIndex, minIndex);
                }

                nx[outIndex] = xs[minIndex];
                ny[outIndex] = ys[minIndex];
                outIndex++;
                if (maxIndex != minIndex)
                {
                    nx[outIndex] = xs[maxIndex];
                    ny[outIndex] = ys[maxIndex];
                    outIndex++;
                }
            }

            if (outIndex < nx.Length)
            {
                Array.Resize(ref nx, outIndex);
                Array.Resize(ref ny, outIndex);
            }

            return (nx, ny);
        }

        /// <summary>
        /// 在视觉树中查找指定类型的子元素（预览图表位于 DataTemplate 内，无 x:Name 可引用）
        /// </summary>
        private static T? FindVisualChild<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                System.Windows.DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T typed)
                {
                    return typed;
                }

                T? result = FindVisualChild<T>(child);
                if (result is not null)
                {
                    return result;
                }
            }

            return null;
        }
    }
}

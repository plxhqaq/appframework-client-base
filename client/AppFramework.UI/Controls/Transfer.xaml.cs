using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 字符串到可见性转换器
    /// </summary>
    public class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            string? strValue = value as string;
            return !string.IsNullOrEmpty(strValue) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// Transfer.xaml 的交互逻辑
    /// </summary>
    public partial class Transfer : UserControl
    {
        public Transfer()
        {
            InitializeComponent();
            // 监听SelectedItems的集合变化
            DependencyPropertyDescriptor.FromProperty(SelectedItemsProperty, typeof(Transfer))
                .AddValueChanged(this, OnSelectedItemsChanged);

            // 监听DisplayMemberPath变化
            DependencyPropertyDescriptor.FromProperty(DisplayMemberPathProperty, typeof(Transfer))
                .AddValueChanged(this, OnDisplayMemberPathChanged);

            // 监听MaxHeight变化
            DependencyPropertyDescriptor.FromProperty(MaxHeightProperty, typeof(Transfer))
                .AddValueChanged(this, OnMaxHeightChanged);

            // 监听IsMoveEnable变化
            DependencyPropertyDescriptor.FromProperty(IsMoveEnableProperty, typeof(Transfer))
                .AddValueChanged(this, OnIsMoveEnableChanged);

            // 初始化控件状态
            UpdateControlState();
        }

        // LeftTitle依赖属性
        public static readonly DependencyProperty LeftTitleProperty =
            DependencyProperty.Register(
                nameof(LeftTitle),
                typeof(string),
                typeof(Transfer),
                new PropertyMetadata(string.Empty));

        public string LeftTitle
        {
            get { return (string)GetValue(LeftTitleProperty); }
            set { SetValue(LeftTitleProperty, value); }
        }

        // RightTitle依赖属性
        public static readonly DependencyProperty RightTitleProperty =
            DependencyProperty.Register(
                nameof(RightTitle),
                typeof(string),
                typeof(Transfer),
                new PropertyMetadata(string.Empty));

        public string RightTitle
        {
            get { return (string)GetValue(RightTitleProperty); }
            set { SetValue(RightTitleProperty, value); }
        }

        // TitleFontSize依赖属性
        public static readonly DependencyProperty TitleFontSizeProperty =
            DependencyProperty.Register(
                nameof(TitleFontSize),
                typeof(double),
                typeof(Transfer),
                new PropertyMetadata(14.0));

        public double TitleFontSize
        {
            get { return (double)GetValue(TitleFontSizeProperty); }
            set { SetValue(TitleFontSizeProperty, value); }
        }

        // IsMoveEnable依赖属性
        public static readonly DependencyProperty IsMoveEnableProperty =
            DependencyProperty.Register(
                nameof(IsMoveEnable),
                typeof(bool),
                typeof(Transfer),
                new PropertyMetadata(true, OnIsMoveEnableChanged));

        public bool IsMoveEnable
        {
            get { return (bool)GetValue(IsMoveEnableProperty); }
            set { SetValue(IsMoveEnableProperty, value); }
        }

        // IsMoveEnable变化时的回调
        private static void OnIsMoveEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Transfer)d).UpdateControlState();
        }

        // 当IsMoveEnable变化时更新控件状态
        private void OnIsMoveEnableChanged(object? sender, EventArgs e)
        {
            UpdateControlState();
        }

        // 更新控件状态
        private void UpdateControlState()
        {
            // 启用或禁用中间按钮
            ToRightButton.IsEnabled = IsMoveEnable;
            ToLeftButton.IsEnabled = IsMoveEnable;
            ToAllRightButton.IsEnabled = IsMoveEnable;
            ToAllLeftButton.IsEnabled = IsMoveEnable;

        }


        // 查找可视化树中的子元素
        private T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild)
                    return typedChild;

                var result = FindVisualChild<T>(child);
                if (result != null)
                    return result;
            }
            return null;
        }

        // MaxHeight依赖属性
        public static new readonly DependencyProperty MaxHeightProperty =
            DependencyProperty.Register(
                nameof(MaxHeight),
                typeof(double),
                typeof(Transfer),
                new PropertyMetadata(double.PositiveInfinity, OnMaxHeightChanged));

        public new double MaxHeight
        {
            get { return (double)GetValue(MaxHeightProperty); }
            set { SetValue(MaxHeightProperty, value); }
        }

        // MaxHeight变化时的回调
        private static void OnMaxHeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Transfer)d).UpdateListBoxMaxHeight();
        }

        // 当MaxHeight变化时更新ListBox的MaxHeight属性
        private void OnMaxHeightChanged(object? sender, EventArgs e)
        {
            UpdateListBoxMaxHeight();
        }

        // 更新ListBox的MaxHeight属性
        private void UpdateListBoxMaxHeight()
        {
            LeftListBox.MaxHeight = MaxHeight;
            RightListBox.MaxHeight = MaxHeight;
        }

        // 当DisplayMemberPath变化时更新ListBox的ItemTemplate
        private void OnDisplayMemberPathChanged(object? sender, EventArgs e)
        {
            UpdateListBoxItemTemplates();
        }

        // 更新ListBox的ItemTemplate以使用DisplayMemberPath
        private void UpdateListBoxItemTemplates()
        {
            // 为左侧ListBox创建ItemTemplate
            var leftDataTemplate = new DataTemplate();
            var leftStackPanelFactory = new FrameworkElementFactory(typeof(StackPanel));
            leftStackPanelFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            // 创建CheckBox
            var leftCheckBoxFactory = new FrameworkElementFactory(typeof(CheckBox));
            leftCheckBoxFactory.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1) });

            // 创建TextBlock
            var leftTextBlockFactory = new FrameworkElementFactory(typeof(TextBlock));
            leftTextBlockFactory.SetValue(TextBlock.MarginProperty, new Thickness(5, 0, 0, 0));

            // 设置TextBlock的文本绑定
            if (!string.IsNullOrEmpty(DisplayMemberPath))
            {
                leftTextBlockFactory.SetBinding(TextBlock.TextProperty, new Binding(DisplayMemberPath));
            }
            else
            {
                leftTextBlockFactory.SetBinding(TextBlock.TextProperty, new Binding());
            }

            leftStackPanelFactory.AppendChild(leftCheckBoxFactory);
            leftStackPanelFactory.AppendChild(leftTextBlockFactory);
            leftDataTemplate.VisualTree = leftStackPanelFactory;

            // 为右侧ListBox创建ItemTemplate
            var rightDataTemplate = new DataTemplate();
            var rightStackPanelFactory = new FrameworkElementFactory(typeof(StackPanel));
            rightStackPanelFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            // 创建CheckBox
            var rightCheckBoxFactory = new FrameworkElementFactory(typeof(CheckBox));
            rightCheckBoxFactory.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1) });

            // 创建TextBlock
            var rightTextBlockFactory = new FrameworkElementFactory(typeof(TextBlock));
            rightTextBlockFactory.SetValue(TextBlock.MarginProperty, new Thickness(5, 0, 0, 0));

            // 设置TextBlock的文本绑定
            if (!string.IsNullOrEmpty(DisplayMemberPath))
            {
                rightTextBlockFactory.SetBinding(TextBlock.TextProperty, new Binding(DisplayMemberPath));
            }
            else
            {
                rightTextBlockFactory.SetBinding(TextBlock.TextProperty, new Binding());
            }

            rightStackPanelFactory.AppendChild(rightCheckBoxFactory);
            rightStackPanelFactory.AppendChild(rightTextBlockFactory);
            rightDataTemplate.VisualTree = rightStackPanelFactory;

            // 应用ItemTemplate
            LeftListBox.ItemTemplate = leftDataTemplate;
            RightListBox.ItemTemplate = rightDataTemplate;
        }

        // ItemSource依赖属性
        public static readonly DependencyProperty ItemSourceProperty =
            DependencyProperty.Register(
                nameof(ItemSource),
                typeof(IEnumerable),
                typeof(Transfer),
                new PropertyMetadata(null, OnItemSourceChanged));

        public IEnumerable ItemSource
        {
            get { return (IEnumerable)GetValue(ItemSourceProperty); }
            set { SetValue(ItemSourceProperty, value); }
        }

        // SelectedItems依赖属性
        public static readonly DependencyProperty SelectedItemsProperty =
            DependencyProperty.Register(
                nameof(SelectedItems),
                typeof(IList),
                typeof(Transfer),
                new PropertyMetadata(null, OnSelectedItemsChanged));

        public IList SelectedItems
        {
            get { return (IList)GetValue(SelectedItemsProperty); }
            set { SetValue(SelectedItemsProperty, value); }
        }

        // DisplayMemberPath依赖属性
        public static readonly DependencyProperty DisplayMemberPathProperty =
            DependencyProperty.Register(
                nameof(DisplayMemberPath),
                typeof(string),
                typeof(Transfer),
                new PropertyMetadata(string.Empty, OnDisplayMemberPathChanged));

        // DisplayMemberPath变化时的回调
        private static void OnDisplayMemberPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Transfer)d).UpdateListBoxItemTemplates();
        }

        public string DisplayMemberPath
        {
            get { return (string)GetValue(DisplayMemberPathProperty); }
            set { SetValue(DisplayMemberPathProperty, value); }
        }

        // LeftItems属性 - 自动计算，不需要依赖属性
        private ObservableCollection<object> _leftItems = [];
        public ObservableCollection<object> LeftItems
        {
            get { return _leftItems; }
            set { _leftItems = value; }
        }

        // ItemSource变化时更新LeftItems
        private static void OnItemSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Transfer)d).UpdateLeftItems();
            // 如果ItemSource是INotifyCollectionChanged，监听其变化
            if (e.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= ((Transfer)d).OnItemSourceCollectionChanged;
            }
            if (e.NewValue is INotifyCollectionChanged newCollection)
            {
                newCollection.CollectionChanged += ((Transfer)d).OnItemSourceCollectionChanged;
            }
        }

        // SelectedItems变化时更新LeftItems
        private static void OnSelectedItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((Transfer)d).UpdateLeftItems();
            // 如果SelectedItems是INotifyCollectionChanged，监听其变化
            if (e.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= ((Transfer)d).OnSelectedItemsCollectionChanged;
            }
            if (e.NewValue is INotifyCollectionChanged newCollection)
            {
                newCollection.CollectionChanged += ((Transfer)d).OnSelectedItemsCollectionChanged;
            }
        }

        // 监听SelectedItems变化的回调
        private void OnSelectedItemsChanged(object? sender, EventArgs e)
        {
            UpdateLeftItems();
        }

        // 监听ItemSource集合变化
        private void OnItemSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateLeftItems();
        }

        // 监听SelectedItems集合变化
        private void OnSelectedItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateLeftItems();
        }

        // 更新LeftItems - ItemSource减去SelectedItems
        private void UpdateLeftItems()
        {
            LeftItems.Clear();
            if (ItemSource == null || SelectedItems == null)
                return;

            var selectedSet = new HashSet<object>(SelectedItems.Cast<object>());
            foreach (var item in ItemSource)
            {
                if (!selectedSet.Contains(item))
                {
                    LeftItems.Add(item);
                }
            }

            // 确保ItemTemplate已正确设置
            UpdateListBoxItemTemplates();

            // 确保MaxHeight已正确设置
            UpdateListBoxMaxHeight();

            // 确保控件状态正确更新
            UpdateControlState();
        }

        // 移动到右侧按钮点击事件
        private void ToRightButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItems == null)
                return;

            var selectedItems = LeftListBox.SelectedItems.Cast<object>().ToList();
            foreach (var item in selectedItems)
            {
                if (!SelectedItems.Contains(item))
                {
                    SelectedItems.Add(item);
                }
            }
            // 刷新左侧列表
            UpdateLeftItems();
            // 刷新右侧列表 - 通过重新绑定触发UI更新
            RefreshRightListBoxBinding();
            // 清除选择
            LeftListBox.SelectedItems.Clear();
        }

        // 移动到左侧按钮点击事件
        private void ToLeftButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItems == null)
                return;

            var selectedItems = RightListBox.SelectedItems.Cast<object>().ToList();
            foreach (var item in selectedItems)
            {
                SelectedItems.Remove(item);
            }
            // 刷新左侧列表
            UpdateLeftItems();
            // 刷新右侧列表 - 通过重新绑定触发UI更新
            RefreshRightListBoxBinding();
            // 清除选择
            RightListBox.SelectedItems.Clear();
        }

        // 全部右移按钮点击事件
        private void ToAllRightButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItems == null)
                return;

            // 将左侧所有项添加到右侧
            foreach (var item in LeftItems.ToList())
            {
                if (!SelectedItems.Contains(item))
                {
                    SelectedItems.Add(item);
                }
            }
            // 刷新左侧列表
            UpdateLeftItems();
            // 刷新右侧列表 - 通过重新绑定触发UI更新
            RefreshRightListBoxBinding();
            // 清除选择
            LeftListBox.SelectedItems.Clear();
        }

        // 全部左移按钮点击事件
        private void ToAllLeftButton_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedItems == null)
                return;

            // 将右侧所有项移回左侧
            var itemsToRemove = SelectedItems.Cast<object>().ToList();
            foreach (var item in itemsToRemove)
            {
                SelectedItems.Remove(item);
            }
            // 刷新左侧列表
            UpdateLeftItems();
            // 刷新右侧列表 - 通过重新绑定触发UI更新
            RefreshRightListBoxBinding();
            // 清除选择
            RightListBox.SelectedItems.Clear();
        }

        // 刷新右侧列表的绑定，确保UI能够正确更新
        private void RefreshRightListBoxBinding()
        {
            // 获取当前绑定
            var binding = BindingOperations.GetBinding(RightListBox, ListBox.ItemsSourceProperty);
            if (binding != null)
            {
                // 清除绑定并重新应用绑定，强制UI更新
                BindingOperations.ClearBinding(RightListBox, ListBox.ItemsSourceProperty);
                BindingOperations.SetBinding(RightListBox, ListBox.ItemsSourceProperty, binding);
            }
        }
    }
}
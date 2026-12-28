using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls;

/// <summary>
/// A SettingCardStyle border that keeps its existing card content and bindings intact,
/// while moving the title/header into a collapsible header. Cards start expanded;
/// card-heavy pages opt into a collapsed initial state per card.
/// </summary>
public class CollapsibleSettingCard : Border
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(object), typeof(CollapsibleSettingCard), new PropertyMetadata(null, OnHeaderChanged));

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(CollapsibleSettingCard),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsExpandedChanged));

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    private Grid? _layout;
    private Grid? _headerRow;
    private ContentPresenter? _body;
    private TextBlock? _arrow;
    private TextBlock? _headerText;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        var original = Child;
        if (original == null || _layout != null)
            return;

        var header = Header is UIElement headerElement
            ? headerElement
            : Header != null
                ? _headerText = new TextBlock
                {
                    Text = Header.ToString(),
                    Style = TryFindResource("SettingCardTitleStyle") as Style
                }
                : ExtractHeader(original);
        if (header is FrameworkElement headerFramework)
            headerFramework.Margin = new Thickness(headerFramework.Margin.Left, 0, headerFramework.Margin.Right, 0);
        _layout = new Grid();
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // 星号行在无界高（Auto 行/StackPanel）下等同 Auto；有界高（外层星号行）时内容区铺满剩余高度
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 透明铺满整行，标题行空白区域也能命中测试并触发展开/折叠。
        _headerRow = new Grid
        {
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };
        _headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (header != null)
            headerHost.Children.Add(header);

        _arrow = new TextBlock
        {
            // 与侧栏一级菜单同款：字体图标 chevron + 0↔90° 旋转（展开 90°）。
            Text = "\ue61d",
            FontFamily = TryFindResource("SideBarIconFont") as FontFamily,
            Margin = new Thickness(10, 0, 0, 0),
            FontSize = 12,
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(IsExpanded ? 90 : 0)
        };
        Grid.SetColumn(_arrow, 1);
        Grid.SetColumn(headerHost, 0);
        _headerRow.Children.Add(headerHost);
        _headerRow.Children.Add(_arrow);
        _layout.Children.Add(_headerRow);

        _body = new ContentPresenter { Content = original, HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetRow(_body, 1);
        _layout.Children.Add(_body);

        // Reparenting preserves DataContext inheritance and every existing x:Name/binding.
        Child = _layout;
        UpdateExpanded(animate: false);
    }

    private static UIElement? ExtractHeader(UIElement root)
    {
        UIElement? candidate = FindTitle(root);
        if (root is StackPanel stack && stack.Children.Count > 0)
        {
            var first = stack.Children[0];
            if (first is TextBlock or Label && !ContainsEntry(first))
                return Detach(first, root);
            // Existing cards consistently put a title row (or a title-only TextBlock) first.
            if (candidate is not null && ReferenceEquals(FindTitle(first), candidate) && !ContainsEntry(first))
                return Detach(first, root);
        }

        if (root is Grid grid && grid.Children.Count == 1)
        {
            var first = grid.Children[0];
            if (first is TextBlock or Label && !ContainsEntry(first))
                return Detach(first, root);
            if (candidate is not null && ReferenceEquals(FindTitle(first), candidate) && !ContainsEntry(first))
                return Detach(first, root);
        }

        if (candidate == null)
            return null;

        // Mixed layouts (for example a title column in a Grid) keep their original layout;
        // only the title element is detached. Empty title columns shrink to their content.
        var parent = VisualTreeHelper.GetParent(candidate) as Panel;
        var parentGrid = parent as Grid;
        if (parent != null)
        {
            var column = Grid.GetColumn(candidate);
            var row = Grid.GetRow(candidate);
            parent.Children.Remove(candidate);
            if (parentGrid != null && column < parentGrid.ColumnDefinitions.Count &&
                !parentGrid.Children.Cast<UIElement>().Any(item => Grid.GetColumn(item) == column))
                parentGrid.ColumnDefinitions[column].Width = GridLength.Auto;
            if (parentGrid != null && row < parentGrid.RowDefinitions.Count &&
                !parentGrid.Children.Cast<UIElement>().Any(item => Grid.GetRow(item) == row))
                parentGrid.RowDefinitions[row].Height = GridLength.Auto;
        }

        return candidate;
    }

    private static UIElement? Detach(UIElement header, UIElement root)
    {
        if (root is Panel panel)
            panel.Children.Remove(header);
        return header;
    }

    private static UIElement? FindTitle(DependencyObject root)
    {
        var titleStyle = Application.Current?.TryFindResource("SettingCardTitleStyle") as Style;
        if (titleStyle != null)
        {
            var styledTitle = FindDescendant(root, item => item is TextBlock text &&
                Equals(text.Style, titleStyle));
            if (styledTitle != null)
                return styledTitle;
        }

        var groupTitleStyle = Application.Current?.TryFindResource("GroupTitleStyle") as Style;
        if (groupTitleStyle != null)
        {
            var groupTitle = FindDescendant(root, item => item is TextBlock text &&
                Equals(text.Style, groupTitleStyle));
            if (groupTitle != null)
                return groupTitle;
        }

        return null;
    }

    private static UIElement? FindDescendant(DependencyObject root, Predicate<DependencyObject> predicate)
    {
        if (predicate(root))
            return root as UIElement;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is CollapsibleSettingCard)
                continue;
            var result = FindDescendant(child, predicate);
            if (result != null)
                return result;
        }
        return null;
    }

    private static bool IsVisualDescendant(DependencyObject source, DependencyObject ancestor)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, ancestor))
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool ContainsEntry(DependencyObject root)
    {
        // A ToggleButton/CheckBox in the title row is the card's enable switch and stays
        // in the header; command buttons and entry controls keep the row in the body.
        if (root is ToggleButton)
            return false;
        if (root is TextBoxBase || root is Selector || root is ButtonBase || root is PasswordBox)
            return true;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is CollapsibleSettingCard)
                continue;
            if (ContainsEntry(child))
                return true;
        }
        return false;
    }

    private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CollapsibleSettingCard card && card._headerText != null)
            card._headerText.Text = e.NewValue?.ToString();
    }

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CollapsibleSettingCard card)
            card.UpdateExpanded(animate: card.IsLoaded);
    }

    private void UpdateExpanded(bool animate)
    {
        if (_body != null)
        {
            if (IsExpanded)
            {
                _body.Visibility = Visibility.Visible;
                if (animate && MotionManager.ShouldAnimate)
                {
                    _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, MotionManager.LocalDuration)
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                }
                else
                {
                    _body.BeginAnimation(OpacityProperty, null);
                    _body.Opacity = 1;
                }
            }
            else
            {
                // 折叠立即收拢，避免退场动画期间留下空白占位。
                _body.BeginAnimation(OpacityProperty, null);
                _body.Opacity = 1;
                _body.Visibility = Visibility.Collapsed;
            }
        }

        if (_arrow?.RenderTransform is RotateTransform rotate)
        {
            double angle = IsExpanded ? 90 : 0;
            if (animate && MotionManager.ShouldAnimate)
            {
                rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(angle, MotionManager.LocalDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else
            {
                rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                rotate.Angle = angle;
            }
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (_headerRow == null || e.Handled)
            return;

        var source = e.OriginalSource as DependencyObject;
        // ComboBox 等弹出层是独立视觉树，点击选项时事件经捕获冒泡到卡片，
        // 但来源不在标题行内；若继续按标题点击处理会把整张卡片折叠。
        if (source is not Visual || !IsVisualDescendant(source, _headerRow))
            return;

        while (source != null && source != _headerRow)
        {
            // Template children such as switch tracks/thumbs must be excluded together
            // with their owning ButtonBase before handling the header click.
            if (source is ButtonBase || source is TextBoxBase || source is Selector || source is PasswordBox)
                return;
            source = VisualTreeHelper.GetParent(source);
        }

        IsExpanded = !IsExpanded;
        e.Handled = true;
    }
}

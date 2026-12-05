using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 卡片底部操作区：危险操作固定靠左、常规操作固定靠右。
    /// 与 <see cref="SettingsCard.Footer"/> 配套使用。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public partial class CardFooterActions : UserControl
    {
        public CardFooterActions()
        {
            InitializeComponent();
            Loaded += (_, _) => UpdateSlots();
        }

        #region Danger

        public static readonly DependencyProperty DangerProperty = DependencyProperty.Register(
            nameof(Danger), typeof(object), typeof(CardFooterActions),
            new PropertyMetadata(null, OnSlotChanged));

        /// <summary>左侧危险操作（删除 / 解绑等）。</summary>
        public object? Danger
        {
            get => GetValue(DangerProperty);
            set => SetValue(DangerProperty, value);
        }

        #endregion

        #region Actions

        public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
            nameof(Actions), typeof(object), typeof(CardFooterActions),
            new PropertyMetadata(null, OnSlotChanged));

        /// <summary>右侧常规操作组。</summary>
        public object? Actions
        {
            get => GetValue(ActionsProperty);
            set => SetValue(ActionsProperty, value);
        }

        #endregion

        private static void OnSlotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CardFooterActions actions && actions.DangerPresenter != null)
            {
                actions.UpdateSlots();
            }
        }

        private void UpdateSlots()
        {
            DangerPresenter.Visibility = Danger is not null ? Visibility.Visible : Visibility.Collapsed;
            ActionsPresenter.Visibility = Actions is not null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

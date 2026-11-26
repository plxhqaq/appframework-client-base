using System.Windows;
using System.Windows.Input;
using AppFramework.UI.Controls;

namespace AppFramework.View.Shared
{
    /// <summary>
    /// 设置页底部统一操作栏（上边框 + 恢复默认 / 重置 / 保存）。
    ///
    /// 把原先在连接 / 硬件等设置页各写一遍的三按钮栈收敛到一处：版式、图标、文案、
    /// 尺寸只在控件内定义一次；调用点只需把命令 / 使能 / 保存态绑到依赖属性即可。
    /// 档案页无「恢复默认」语义，置 <see cref="ShowResetToDefault"/> 为 false 收起该按钮。
    /// </summary>
    public partial class SettingActionBar : System.Windows.Controls.UserControl
    {
        public SettingActionBar()
        {
            InitializeComponent();
        }

        #region ResetToDefaultCommand

        public static readonly DependencyProperty ResetToDefaultCommandProperty = DependencyProperty.Register(
            nameof(ResetToDefaultCommand), typeof(ICommand), typeof(SettingActionBar), new PropertyMetadata(null));

        public ICommand? ResetToDefaultCommand
        {
            get => (ICommand?)GetValue(ResetToDefaultCommandProperty);
            set => SetValue(ResetToDefaultCommandProperty, value);
        }

        #endregion

        #region ResetCommand

        public static readonly DependencyProperty ResetCommandProperty = DependencyProperty.Register(
            nameof(ResetCommand), typeof(ICommand), typeof(SettingActionBar), new PropertyMetadata(null));

        public ICommand? ResetCommand
        {
            get => (ICommand?)GetValue(ResetCommandProperty);
            set => SetValue(ResetCommandProperty, value);
        }

        #endregion

        #region SaveCommand

        public static readonly DependencyProperty SaveCommandProperty = DependencyProperty.Register(
            nameof(SaveCommand), typeof(ICommand), typeof(SettingActionBar), new PropertyMetadata(null));

        public ICommand? SaveCommand
        {
            get => (ICommand?)GetValue(SaveCommandProperty);
            set => SetValue(SaveCommandProperty, value);
        }

        #endregion

        #region SaveButtonState

        public static readonly DependencyProperty SaveButtonStateProperty = DependencyProperty.Register(
            nameof(SaveButtonState), typeof(SaveButtonState), typeof(SettingActionBar),
            new FrameworkPropertyMetadata(SaveButtonState.Default, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>保存按钮的提交状态，与 ViewModel 的 ButtonState 双向联动。</summary>
        public SaveButtonState SaveButtonState
        {
            get => (SaveButtonState)GetValue(SaveButtonStateProperty);
            set => SetValue(SaveButtonStateProperty, value);
        }

        #endregion

        #region CanReset / CanSave

        public static readonly DependencyProperty CanResetProperty = DependencyProperty.Register(
            nameof(CanReset), typeof(bool), typeof(SettingActionBar), new PropertyMetadata(true));

        public bool CanReset
        {
            get => (bool)GetValue(CanResetProperty);
            set => SetValue(CanResetProperty, value);
        }

        public static readonly DependencyProperty CanSaveProperty = DependencyProperty.Register(
            nameof(CanSave), typeof(bool), typeof(SettingActionBar), new PropertyMetadata(true));

        public bool CanSave
        {
            get => (bool)GetValue(CanSaveProperty);
            set => SetValue(CanSaveProperty, value);
        }

        #endregion

        #region ShowResetToDefault

        public static readonly DependencyProperty ShowResetToDefaultProperty = DependencyProperty.Register(
            nameof(ShowResetToDefault), typeof(bool), typeof(SettingActionBar),
            new PropertyMetadata(true, OnShowResetToDefaultChanged));

        /// <summary>是否显示「恢复默认」按钮；档案等无系统默认来源的页面置 false。</summary>
        public bool ShowResetToDefault
        {
            get => (bool)GetValue(ShowResetToDefaultProperty);
            set => SetValue(ShowResetToDefaultProperty, value);
        }

        private static void OnShowResetToDefaultChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SettingActionBar bar && bar.ResetToDefaultButton != null)
            {
                bar.ResetToDefaultButton.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        #endregion

        #region BackCommand / ShowBack

        public static readonly DependencyProperty BackCommandProperty = DependencyProperty.Register(
            nameof(BackCommand), typeof(ICommand), typeof(SettingActionBar), new PropertyMetadata(null));

        /// <summary>「返回」命令（由调用点绑定各自 ViewModel 的返回操作）。</summary>
        public ICommand? BackCommand
        {
            get => (ICommand?)GetValue(BackCommandProperty);
            set => SetValue(BackCommandProperty, value);
        }

        public static readonly DependencyProperty ShowBackProperty = DependencyProperty.Register(
            nameof(ShowBack), typeof(bool), typeof(SettingActionBar),
            new PropertyMetadata(false, OnShowBackChanged));

        /// <summary>是否显示「返回」按钮；仅需从编辑区回到管理区的页面（如档案页）置 true。</summary>
        public bool ShowBack
        {
            get => (bool)GetValue(ShowBackProperty);
            set => SetValue(ShowBackProperty, value);
        }

        private static void OnShowBackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SettingActionBar bar && bar.BackButton != null)
            {
                bar.BackButton.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        #endregion
    }
}

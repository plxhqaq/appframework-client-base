using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 提交类按钮的状态机取值
    /// </summary>
    public enum SaveButtonState
    {
        /// <summary>常态，可点击</summary>
        Default,
        /// <summary>进行中，显示加载圈</summary>
        Saving,
        /// <summary>成功，显示对勾并在 <see cref="SaveButtonControl.CompletedShowTime"/> 后自动复位</summary>
        Success,
        /// <summary>失败，显示叉号并自动复位</summary>
        Failed
    }

    /// <summary>
    /// 带"提交状态反馈"的按钮：常态显示调用方给的图标 + 文字，进入 Saving/Success/Failed 后
    /// 在同一个图标槽里换成加载圈 / 对勾 / 叉号，并按状态换底色。
    ///
    /// 它继承 <see cref="IconButtonControl"/>，因此图标槽、文字与字号的度量与全程序其它
    /// 带图标按钮完全一致（旧实现是 UserControl 里再包一个 Button，尺寸靠 11 条 AncestorType
    /// 绑定手工转发，与同行按钮必然对不齐）。
    ///
    /// 常态长什么样（描边 / 主色实底 / 危险色）完全由调用点的 Style 决定，本控件不插手：
    /// 主操作（保存、查询）写 Style="{StaticResource SettingPrimaryButtonStyle}" 或 ButtonPrimary，
    /// 次要操作（重置、导出）写 SettingButtonStyle 或 ButtonBaseStyle。旧实现靠 InitialButtonStyle
    /// 加内部换 Style 达到同一效果（且不传时默认落到 ButtonPrimary），换 Style 会连内距和高度一起变，
    /// 保存过程中按钮尺寸跳动；这里改为只换 Background / BorderBrush / Foreground 三个画刷
    /// （进状态前抓本地值快照、回常态原样恢复），尺寸全程不变，状态色也不受常态是哪套 Style 影响。
    /// </summary>
    public class SaveButtonControl : IconButtonControl
    {
        /// <summary>状态视觉内容模板的资源键，模板定义在 Themes/Controls/AntButton.xaml</summary>
        private const string StateContentTemplateKey = "AntSaveButtonContentTemplate";

        private DispatcherTimer? _resetTimer;

        // 进入非 Default 状态前抓一份调用点视觉（只抓本地值），回 Default 时按原来源恢复
        private bool _visualCaptured;
        private object _idleBackground = DependencyProperty.UnsetValue;
        private object _idleBorderBrush = DependencyProperty.UnsetValue;
        private object _idleForeground = DependencyProperty.UnsetValue;

        public SaveButtonControl()
        {
            // 覆盖基类的"图标 + 文字"模板，换成带状态视觉的版本
            ApplyContentTemplate(StateContentTemplateKey);
        }

        static SaveButtonControl()
        {
            // 不给文字时的默认文案只能走元数据默认值，不能走构造器或 Initialized 里的 SetValue：
            // 模板内 XAML 赋的 Content 实测落在“高于默认值、低于本地值”那一档（ReadLocalValue 拿到的是
            // UnsetValue 但值确实生效），因此任何本地值写入都会把调用点的文字盖掉（表现成
            // “模板内的提交按钮永远只显示『保存』”）。元数据默认值能被调用点（含模板内）的赋值覆盖。
            // 与原写法一致：默认文案按启动时的语言取一次，不做运行时切换跟新。
            ContentProperty.OverrideMetadata(typeof(SaveButtonControl),
                new FrameworkPropertyMetadata(LanguageManager.Instance["SBC_Save"]));
        }

        #region SaveButtonState

        public static readonly DependencyProperty SaveButtonStateProperty = DependencyProperty.Register(
            nameof(SaveButtonState), typeof(SaveButtonState), typeof(SaveButtonControl),
            new FrameworkPropertyMetadata(
                SaveButtonState.Default,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSaveButtonStateChanged,
                null,
                false,
                UpdateSourceTrigger.PropertyChanged));

        /// <summary>
        /// 按钮状态。VM 侧可双向绑定：置为 Saving 开始转圈，置为 Success/Failed 显示结果并自动复位。
        /// </summary>
        public SaveButtonState SaveButtonState
        {
            get => (SaveButtonState)GetValue(SaveButtonStateProperty);
            set => SetValue(SaveButtonStateProperty, value);
        }

        private static void OnSaveButtonStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((SaveButtonControl)d).ApplyState();

        #endregion

        #region CompletedShowTime

        public static readonly DependencyProperty CompletedShowTimeProperty = DependencyProperty.Register(
            nameof(CompletedShowTime), typeof(int), typeof(SaveButtonControl), new PropertyMetadata(2000));

        /// <summary>
        /// 成功/失败状态的停留毫秒数，到期自动回 Default；置 0 表示立即复位（不等结果被看见）。
        /// </summary>
        public int CompletedShowTime
        {
            get => (int)GetValue(CompletedShowTimeProperty);
            set => SetValue(CompletedShowTimeProperty, value);
        }

        #endregion

        /// <summary>
        /// 状态期间吞掉点击：旧实现靠内层 Button 置 IsEnabled=false 达到同样效果，
        /// 但那是包了一层 UserControl 才做得到的事，这里 Command/Click 都是本控件自己的属性。
        /// </summary>
        protected override void OnClick()
        {
            if (SaveButtonState != SaveButtonState.Default)
            {
                return;
            }

            base.OnClick();
        }

        private void ApplyState()
        {
            // VM 可能在后台线程改状态，一切视觉变更回到 UI 线程做
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(ApplyState);
                return;
            }

            StopResetTimer();

            switch (SaveButtonState)
            {
                case SaveButtonState.Default:
                    RestoreIdleVisuals();
                    break;

                case SaveButtonState.Saving:
                    CaptureIdleVisuals();
                    // 进行中：退到中性底（与旧实现切 ButtonBaseStyle 的观感一致），不抢结果色的注意力
                    // 注意这里用 RegionBrush/BorderBrush 覆盖，主色实底按钮转圈时会暂时变描边态
                    ApplyStateVisuals("RegionBrush", "BorderBrush", "PrimaryTextBrush");
                    break;

                case SaveButtonState.Success:
                    CaptureIdleVisuals();
                    ApplyStateVisuals("SuccessBrush", "SuccessBrush", "OnPrimaryTextBrush");
                    ScheduleReset();
                    break;

                case SaveButtonState.Failed:
                    CaptureIdleVisuals();
                    ApplyStateVisuals("DangerBrush", "DangerBrush", "ReverseTextBrush");
                    ScheduleReset();
                    break;
            }
        }

        private void CaptureIdleVisuals()
        {
            if (_visualCaptured)
            {
                return;
            }

            // 只存本地值：样式 Setter 给的画刷（ButtonPrimary 的 PrimaryBrush 等）不入快照，
            // 否则恢复时会把“随主题变色”的样式值固化成一个钉死的画刷
            _idleBackground = ReadLocalValue(BackgroundProperty);
            _idleBorderBrush = ReadLocalValue(BorderBrushProperty);
            _idleForeground = ReadLocalValue(ForegroundProperty);
            _visualCaptured = true;
        }

        private void RestoreIdleVisuals()
        {
            if (!_visualCaptured)
            {
                return;
            }

            Revert(BackgroundProperty, _idleBackground);
            Revert(BorderBrushProperty, _idleBorderBrush);
            Revert(ForegroundProperty, _idleForeground);
            _visualCaptured = false;
        }

        /// <summary>原本没有本地值就 ClearValue（让样式/DynamicResource 重新接管），有则原值写回</summary>
        private void Revert(DependencyProperty property, object captured)
        {
            if (captured == DependencyProperty.UnsetValue)
            {
                ClearValue(property);
            }
            else
            {
                SetValue(property, captured);
            }
        }

        /// <summary>
        /// 换状态三色。画刷取自 App 级资源（AntBrushes 里是 SolidColorBrush + DynamicResource Color），
        /// 拿到引用后主题切换仍会跟着变色。
        /// </summary>
        private void ApplyStateVisuals(string backgroundKey, string borderBrushKey, string foregroundKey)
        {
            var background = FindBrush(backgroundKey);
            var borderBrush = FindBrush(borderBrushKey);
            var foreground = FindBrush(foregroundKey);

            if (background != null)
            {
                SetValue(BackgroundProperty, background);
            }

            if (borderBrush != null)
            {
                SetValue(BorderBrushProperty, borderBrush);
            }

            if (foreground != null)
            {
                SetValue(ForegroundProperty, foreground);
            }
        }

        private static Brush? FindBrush(string key)
            => Application.Current?.Resources is { } resources && resources.Contains(key)
                ? resources[key] as Brush
                : null;

        private void ScheduleReset()
        {
            if (CompletedShowTime <= 0)
            {
                SaveButtonState = SaveButtonState.Default;
                return;
            }

            // 与旧实现一致：最少也要让人看见 500ms
            _resetTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(Math.Max(500, CompletedShowTime))
            };
            _resetTimer.Tick += ResetTimer_Tick;
            _resetTimer.Start();
        }

        private void ResetTimer_Tick(object? sender, EventArgs e)
        {
            StopResetTimer();
            SaveButtonState = SaveButtonState.Default;
        }

        private void StopResetTimer()
        {
            if (_resetTimer == null)
            {
                return;
            }

            _resetTimer.Stop();
            _resetTimer.Tick -= ResetTimer_Tick;
            _resetTimer = null;
        }
    }
}

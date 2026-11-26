using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Core.Internationalization;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 搜索命中标记层：一次搜索的"搜索模式"宿主。把命中集合（当前页内所有可见的命中文本元素）握在自己手里，
    /// 一次只标记其中一个 —— 主色描边环 + 锚定气泡指出位置，底部居中切换区给出「第几条 / 共几条」与上一条/下一条/关闭。
    ///
    /// 与上一版（一次一闪）不同的三件事，都是有理由的：
    /// · 不自动消失：用户要照着命中处去读页面，计时一到就收等于把人家的查找过程打断；退出只由关闭叉、
    ///   清空搜索框（宿主调 <see cref="EndSearch"/>）驱动。
    /// · 命中集合是弱引用：页面切走、虚拟化行被回收都会让元素先死，集合里存的强引用等于把旧页面钉在内存上。
    /// · 跨页不由本层决定：本页走到边界时通过 <see cref="StepPageRequested"/> 问宿主"还有别的命中页吗"，
    ///   宿主导航走了会经既有的"导航→定位"管道再调一次 <see cref="BeginSearch"/>；宿主说没处可去，本层就在本页回绕。
    ///
    /// 为什么是"层 + 按目标矩形定位"，而不是给命中的文本刷底色：整块背景既难看又像被选中，还会与元素
    /// 自己的 Background 本地值打架（还原时机不对就永久留色）；只描边则不改内容任何属性，换肤、
    /// 虚拟化回收、页面切换都不留脏状态。代价是要自己算位置，于是有了下面的坐标系与避让规则。
    ///
    /// 位置与尺寸全由代码写 Canvas.Left/Top 与 Width/Height（Canvas 不做任何排布）：
    /// 环 = 目标矩形每边外扩 <see cref="RingOutset"/>；气泡按「右上 → 左上 → 下方 → 上方」四向避让，
    /// 依据是本层自己的 ActualWidth/Height。跟随靠 LayoutUpdated 重算，收尾必退订。
    /// 切换区不跟随（钉在内容区底部居中）：跟着滚动的按钮条在连点上一条/下一条时会随手指跑掉。
    ///
    /// 失败一律静默：定位是搜索的锦上添花，画不出来就只留切换区继续翻页，绝不弹提示、绝不抛到页面切换上。
    /// </summary>
    public partial class SearchMatchMarkLayer : UserControl
    {
        /// <summary>
        /// 必须显式调 <see cref="InitializeComponent"/>：本类不写这个调用，XAML 那棵树就不会被加载，
        /// <c>RootGrid</c> / <c>MarkCanvas</c> / <c>FindBar</c> 等具名字段全为 null（切换区与描边环一个也画不出来，
        /// 且任何走到位移/显隐的方法都会直接 NRE）。
        /// </summary>
        public SearchMatchMarkLayer()
        {
            InitializeComponent();
        }

        /// <summary>描边环相对目标矩形的外扩（每边 4px，即整体 +8px）：贴着字画环看着像选中，留白才像标记</summary>
        private const double RingOutset = 4;

        /// <summary>气泡与描边环之间的留白，箭头画在这段里</summary>
        private const double CalloutGap = 8;

        /// <summary>左右两侧的气泡上提量：让气泡顶边略高于环顶，读起来是"标在右上角"而不是"贴了张纸"</summary>
        private const double CalloutVerticalNudge = 6;

        /// <summary>本页一个可见命中都找不到时切换区给的话（索引按语言键命中，不代表页面上有 realized 的元素）</summary>
        private const string NoVisibleMatchKey = "SBM_FindNoVisibleMatch";

        /// <summary>箭头几何（底 6 宽、10 高，尖在左/右两端）；上下方位时不画箭头</summary>
        private static readonly Geometry ArrowLeftGeometry = ParseFrozen("M6,0 L0,5 L6,10 Z");
        private static readonly Geometry ArrowRightGeometry = ParseFrozen("M0,0 L6,5 L0,10 Z");

        private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(180);
        private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(180);

        /// <summary>当前页的命中元素（弱引用：页面切走/虚拟化回收后不替它们续命）</summary>
        private readonly List<WeakReference<FrameworkElement>> _matches = [];

        private string _keyword = string.Empty;
        private int _index;
        private FrameworkElement? _target;
        private bool _following;
        private MarkState _state;

        // 气泡只在文案换了之后才需要重量一次：从 LayoutUpdated 里反复 Measure 会把布局白白搅热
        private string _measuredText = string.Empty;
        private Size _measuredCallout;

        /// <summary>显隐只由"搜索模式进/出"驱动，没有计时器参与，状态机因此比上一版简单</summary>
        private enum MarkState
        {
            Hidden,
            Showing,
            Hiding,
        }

        /// <summary>
        /// 切换区走到本页边界时向宿主请求换页（参数 +1 = 下一条、-1 = 上一条，越界回绕由宿主负责）。
        /// 返回 true 表示宿主已经导航走了 —— 新页会经"导航→定位"管道再调 <see cref="BeginSearch"/>，
        /// 本层因此什么都不用做；返回 false 表示没有别的命中页，本层在本页内回绕。
        /// </summary>
        public event Func<int, bool>? StepPageRequested;

        /// <summary>是否处于搜索模式（切换区在屏）。宿主据此决定要不要接管 F3 / Esc 这类按键</summary>
        public bool IsSearchActive => _state == MarkState.Showing;

        /// <summary>
        /// 进入（或换关键词后重进）搜索模式：在 <paramref name="root"/> 这棵视觉树里收集全部可见命中，
        /// 然后标记第一条。关键词为空等于退出。
        /// </summary>
        public void BeginSearch(DependencyObject? root, string? keyword)
        {
            string text = (keyword ?? string.Empty).Trim();
            if (text.Length == 0 || root is null)
            {
                EndSearch();
                return;
            }

            _keyword = text;
            _matches.Clear();
            foreach (FrameworkElement match in TextMatchLocator.CollectMatches(root, text))
            {
                _matches.Add(new WeakReference<FrameworkElement>(match));
            }

            _index = 0;
            ShowCurrent();
        }

        /// <summary>退出搜索模式：环与切换区一起淡出，命中集合当场作废（播动画期间元素仍归动画管，收尾再清）</summary>
        public void EndSearch()
        {
            _matches.Clear();
            _index = 0;
            _keyword = string.Empty;

            if (_state == MarkState.Showing)
            {
                FadeOut();
                return;
            }

            Reset();
        }

        /// <summary>切换区「下一条」/ F3：本页走到边界时先请宿主换页，宿主没处可去才回绕到本页第一条</summary>
        public void StepNext() => Step(1);

        /// <summary>切换区「上一条」/ Shift+F3</summary>
        public void StepPrevious() => Step(-1);

        private void Step(int delta)
        {
            bool moved = delta > 0 ? MoveNext() : MovePrevious();
            if (moved)
            {
                return;
            }

            if (StepPageRequested?.Invoke(delta) == true)
            {
                return;
            }

            if (delta > 0)
            {
                MoveToFirst();
            }
            else
            {
                MoveToLast();
            }
        }

        private bool MoveNext()
        {
            if (_index >= _matches.Count - 1)
            {
                return false;
            }

            _index++;
            return ShowCurrent();
        }

        private bool MovePrevious()
        {
            if (_index <= 0)
            {
                return false;
            }

            _index--;
            return ShowCurrent();
        }

        private void MoveToFirst()
        {
            _index = 0;
            ShowCurrent();
        }

        private void MoveToLast()
        {
            _index = Math.Max(0, _matches.Count - 1);
            ShowCurrent();
        }

        #region 命中显示

        /// <summary>
        /// 把当前序号那条画出来：画不出来的按原因分流处理，因此总数会随回收自己下调。
        /// 返回 false 表示这一刻没有环可画 —— 切换区仍留在屏上（"还没布局好"与"一条都没有"两种话都在条上说清楚）。
        /// </summary>
        private bool ShowCurrent()
        {
            for (int attempt = 0; attempt < _matches.Count; attempt++)
            {
                MatchHealth health = Evaluate(_matches[_index], out FrameworkElement? target);

                // 还在布局/淡入中：不摘、不跳号，等下一次 LayoutUpdated 重试（见 Evaluate 的"为什么不摘"）
                if (health == MatchHealth.Pending)
                {
                    _target = null;
                    MarkCanvas.Visibility = Visibility.Collapsed;
                    EnsureShown();
                    return false;
                }

                if (health == MatchHealth.Ready)
                {
                    _target = target;
                    MarkCanvas.Visibility = Visibility.Visible;

                    // 先滚到可视区再算矩形：不在视口内的元素矩形照样能算，但用户看不到环就等于没标记
                    try
                    {
                        target!.BringIntoView();
                    }
                    catch (Exception)
                    {
                        // 元素已脱离布局时 BringIntoView 会抛；环仍然画得出来，不值得为此中断
                    }

                    MessageText.Text = FormatMessage(_keyword);
                    if (Place())
                    {
                        EnsureShown();
                        return true;
                    }
                }

                // 走到这里 = 已失效（离开视觉树）或量到了尺寸却算不出矩形（跨树 / NaN），两种都不会自己变回来
                PruneAt(_index);
            }

            _target = null;
            MarkCanvas.Visibility = Visibility.Collapsed;
            EnsureShown();
            return false;
        }

        /// <summary>命中的"可标性"：必须区分"没了"和"暂时量不到"，见 <see cref="Evaluate"/></summary>
        private enum MatchHealth
        {
            Ready,
            Pending,
            Gone,
        }

        /// <summary>
        /// 判断一条命中现在该不该标。
        ///
        /// 【为什么不把"暂时不可见/还没尺寸"直接当成失效】导航刚完成那一次 <c>BeginSearch</c> 走在
        /// DispatcherPriority.Loaded，页面切换动画与滚动条出现都还没落定，此时元素的
        /// <c>IsVisible</c> 可能仍是 false、<c>ActualWidth</c> 仍是 0。老实现把这种瞬时状态当 Gone 一次性
        /// 摘光整批命中，用户看到的就是"描边和切换区闪一下就没了"。因此这类只判 Pending（保留、等下一次布局），
        /// 只有 <c>IsLoaded=false</c>（元素确实已从树上摘走：页面切走、虚拟化行回收）才永久剔除。
        /// </summary>
        private static MatchHealth Evaluate(WeakReference<FrameworkElement> reference, out FrameworkElement? element)
        {
            element = null;

            if (!reference.TryGetTarget(out FrameworkElement? target) || target is null || !target.IsLoaded)
            {
                return MatchHealth.Gone;
            }

            if (!target.IsVisible || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            {
                return MatchHealth.Pending;
            }

            element = target;
            return MatchHealth.Ready;
        }

        private void PruneAt(int index)
        {
            if (index < 0 || index >= _matches.Count)
            {
                return;
            }

            _matches.RemoveAt(index);
            if (_index >= _matches.Count)
            {
                _index = Math.Max(0, _matches.Count - 1);
            }

            UpdatePosition();
        }

        /// <summary>
        /// 切换区上屏（第一次进入搜索模式时播淡入）。条必须先回到布局，Opacity 动画才有载体。
        /// 跟随也在这里挂：只要搜索模式还在屏上就得持续重试布局（环可能因为目标还没量出尺寸而暂时画不出来），
        /// 挂在"画成功"那条路径上会让首次就 Pending 的搜索再也没有第二次机会。
        /// </summary>
        private void EnsureShown()
        {
            FindBar.Visibility = Visibility.Visible;
            UpdatePosition();
            AttachFollow();

            if (_state == MarkState.Showing)
            {
                return;
            }

            _state = MarkState.Showing;
            FadeIn();
        }

        /// <summary>条上的位置文案：正常是「第几条/共几条」，一条都画不出来时改说清楚为什么</summary>
        private void UpdatePosition()
        {
            PositionText.Text = _matches.Count == 0
                ? LanguageManager.Instance[NoVisibleMatchKey]
                : $"{_index + 1}/{_matches.Count}";
        }

        private void OnPreviousClick(object sender, RoutedEventArgs e) => StepPrevious();

        private void OnNextClick(object sender, RoutedEventArgs e) => StepNext();

        private void OnCloseClick(object sender, RoutedEventArgs e) => EndSearch();

        #endregion

        #region 位置

        /// <summary>按当前目标矩形重排环、气泡、箭头；返回 false 表示这一刻画不出来</summary>
        private bool Place()
        {
            FrameworkElement? target = _target;
            if (target is null || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            {
                return false;
            }

            Rect bounds;
            try
            {
                bounds = target.TransformToVisual(this).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            }
            catch (Exception)
            {
                // 目标与本层不在同一棵视觉树（页面已被换掉）时 TransformToVisual 会抛，属于正常收尾
                return false;
            }

            if (double.IsNaN(bounds.X) || double.IsNaN(bounds.Y) || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height))
            {
                return false;
            }

            double ringLeft = bounds.X - RingOutset;
            double ringTop = bounds.Y - RingOutset;
            double ringWidth = bounds.Width + RingOutset * 2;
            double ringHeight = bounds.Height + RingOutset * 2;

            Ring.Width = ringWidth;
            Ring.Height = ringHeight;
            Canvas.SetLeft(Ring, ringLeft);
            Canvas.SetTop(Ring, ringTop);

            EnsureCalloutMeasured();
            double calloutWidth = _measuredCallout.Width;
            double calloutHeight = _measuredCallout.Height;

            // 四向避让：先右上（默认位），放不下就换左上，再放不下就往上下退让
            double rightX = ringLeft + ringWidth + CalloutGap;
            double leftX = ringLeft - CalloutGap - calloutWidth;
            double belowY = ringTop + ringHeight + CalloutGap;
            double aboveY = ringTop - CalloutGap - calloutHeight;
            double sideY = ringTop - CalloutVerticalNudge;

            double layerWidth = ActualWidth;
            double layerHeight = ActualHeight;
            bool fitsRight = layerWidth <= 0 || rightX + calloutWidth <= layerWidth;
            bool fitsLeft = layerWidth <= 0 || leftX >= 0;
            bool fitsBelow = layerHeight <= 0 || belowY + calloutHeight <= layerHeight;

            double calloutX;
            double calloutY;
            Geometry? arrowGeometry;
            if (fitsRight)
            {
                calloutX = rightX;
                calloutY = sideY;
                arrowGeometry = ArrowLeftGeometry;
            }
            else if (fitsLeft)
            {
                calloutX = leftX;
                calloutY = sideY;
                arrowGeometry = ArrowRightGeometry;
            }
            else if (fitsBelow)
            {
                calloutX = ringLeft;
                calloutY = belowY;
                arrowGeometry = null;
            }
            else
            {
                calloutX = ringLeft;
                calloutY = aboveY;
                arrowGeometry = null;
            }

            // 上下退让仍可能把气泡推出层外（目标本来就在页面顶/底部），这时钉回可见范围：
            // 宁可气泡压住一点内容，也不要"命中提示自己跑到看不见的地方"
            calloutX = ClampToLayer(calloutX, calloutWidth, layerWidth);
            calloutY = ClampToLayer(calloutY, calloutHeight, layerHeight);

            Canvas.SetLeft(Callout, calloutX);
            Canvas.SetTop(Callout, calloutY);
            PlaceArrow(arrowGeometry, ringLeft, ringWidth, calloutY, calloutHeight);

            return true;
        }

        /// <summary>箭头画在环与气泡之间的留白里（独立于卡片，才能顶到边缘不被 Padding 缩进去）</summary>
        private void PlaceArrow(Geometry? arrowGeometry, double ringLeft, double ringWidth, double calloutY, double calloutHeight)
        {
            if (arrowGeometry is null)
            {
                Arrow.Visibility = Visibility.Collapsed;
                return;
            }

            Arrow.Visibility = Visibility.Visible;
            Arrow.Data = arrowGeometry;
            double arrowX = ReferenceEquals(arrowGeometry, ArrowLeftGeometry)
                ? ringLeft + ringWidth + 2
                : ringLeft - CalloutGap;
            double arrowY = calloutY + calloutHeight / 2 - Arrow.Height / 2;
            Canvas.SetLeft(Arrow, arrowX);
            Canvas.SetTop(Arrow, arrowY);
        }

        private static double ClampToLayer(double offset, double size, double layerSize)
        {
            if (layerSize <= 0)
            {
                // 本层还没量过（首次画早于布局）：不做避让，让 LayoutUpdated 下一次补正
                return offset;
            }

            double max = Math.Max(0, layerSize - size);
            return Math.Min(Math.Max(0, offset), max);
        }

        private void EnsureCalloutMeasured()
        {
            string text = MessageText.Text;
            if (_measuredText == text && _measuredCallout.Width > 0)
            {
                return;
            }

            // Canvas 不给子元素做任何排布，DesiredSize 是唯一可靠的尺寸来源，所以自己量一次
            Callout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _measuredCallout = Callout.DesiredSize;
            _measuredText = text;
        }

        /// <summary>气泡文案：语言键缺失或占位符写法有问题时退回只显示关键词，不能出现空白气泡</summary>
        private static string FormatMessage(string keyword)
        {
            string template = LanguageManager.Instance["SBM_MatchMarkText"];
            if (string.IsNullOrEmpty(template))
            {
                return keyword;
            }

            try
            {
                return string.Format(template, keyword);
            }
            catch (FormatException)
            {
                // 占位符写坏（比如误写成 {1}）也不该让标记层抛到页面上
                return keyword;
            }
        }

        private static Geometry ParseFrozen(string data)
        {
            Geometry geometry = Geometry.Parse(data);
            if (geometry.CanFreeze)
            {
                geometry.Freeze();
            }

            return geometry;
        }

        #endregion

        #region 跟随与淡出

        private void AttachFollow()
        {
            if (_following)
            {
                return;
            }

            _following = true;
            LayoutUpdated += OnLayoutUpdated;
        }

        private void DetachFollow()
        {
            if (!_following)
            {
                return;
            }

            _following = false;
            LayoutUpdated -= OnLayoutUpdated;
        }

        /// <summary>
        /// 页面滚动、Tab 内容重排、虚拟化行补布局都会走到这里。
        /// 必须订阅而不是只算一次：<c>BringIntoView</c> 与滚动容器的布局都是异步完成的，
        /// 跳转那一刻取到的矩形常常还没落到最终位置，只算一次就会"环画在空白处"。
        /// </summary>
        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (_state != MarkState.Showing)
            {
                DetachFollow();
                return;
            }

            // 没有目标：可能是本页确实没有可定位命中，也可能是目标还在布局中（Pending）。
            // 后者必须重试，否则会永远停在"环没画出来"的状态；集合空了则不再空转。
            if (_target is null)
            {
                if (_matches.Count > 0)
                {
                    ShowCurrent();
                }

                return;
            }

            if (!Place())
            {
                // 目标这一刻已经不成立（页面被换掉、虚拟化行被回收）：摘掉并顺延到下一条
                ShowCurrent();
            }
        }

        private void FadeIn() => FadeTo(1d, FadeInDuration);

        private void FadeOut()
        {
            if (_state == MarkState.Hidden)
            {
                return;
            }

            _state = MarkState.Hiding;
            FadeTo(0d, FadeOutDuration, () =>
            {
                // 淡出期间又进了一次搜索模式：这次收尾作废，否则会把新标记抹掉
                if (_state == MarkState.Hiding)
                {
                    Reset();
                }
            });
        }

        /// <summary>
        /// 淡入淡出只能靠动画本身守住终点值（默认 <c>FillBehavior.Hold</c>），不要去抢基值。
        ///
        /// 【为什么不用 FillBehavior.Stop + 先把基值写到终点】两种写法都试过，两种都不成立，实测调用栈为凭：
        /// · 先 <c>SetCurrentValue(to)</c> 再 <c>BeginAnimation</c>：BeginAnimation 当场走
        ///   <c>AnimationStorage.WritePostscript → InvalidateProperty</c>，把本地值覆回动画开始前那个旧值（=0）；
        /// · 先 <c>BeginAnimation</c> 再 <c>SetCurrentValue(to)</c>：基值能暂住，但动画跑到终点时
        ///   <c>AnimationStorage.OnCurrentTimeInvalidated</c> 又把收尾快照（=0）写回本地值。
        /// 两条路的结果相同：淡入跑到 1 后属性回落到 0 —— 用户看到的就是“描边环与切换区闪一下就消失”。
        /// Hold 把终点值交给动画自己拿住：后续一次 BeginAnimation（SnapshotAndReplace）会以当前值为起点接上，
        /// 不会被锁死；真要把动画卸掉的地方（<see cref="Reset"/>）已先 <c>BeginAnimation(null)</c> 再写基值 0。
        /// </summary>
        private void FadeTo(double to, TimeSpan duration, Action? onEnded = null)
        {
            if (!MotionManager.ShouldAnimate)
            {
                // 关掉动画：先卸掉可能还挂着的前一次动画（Hold 会占住属性，不卸就直接写会被压回），
                // 再写终值；收尾回调当场执行 —— 淡出后的 Reset 因此不再等时长，退场即时完成
                RootGrid.BeginAnimation(OpacityProperty, null);
                RootGrid.SetCurrentValue(OpacityProperty, to);
                onEnded?.Invoke();
                return;
            }

            DoubleAnimation animation = new(RootGrid.Opacity, to, duration)
            {
                EasingFunction = TryFindResource("EaseOutCubic") as EasingFunctionBase,
            };
            if (onEnded is not null)
            {
                animation.Completed += (_, _) => onEnded();
            }

            RootGrid.BeginAnimation(OpacityProperty, animation);
        }

        /// <summary>立即回到未显示态（不播动画）：退订、撤目标、作废命中集合、把条收回布局之外</summary>
        private void Reset()
        {
            DetachFollow();
            _target = null;
            _matches.Clear();
            _index = 0;
            _keyword = string.Empty;
            _state = MarkState.Hidden;
            FindBar.Visibility = Visibility.Collapsed;
            MarkCanvas.Visibility = Visibility.Visible;
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.SetCurrentValue(OpacityProperty, 0d);
        }

        /// <summary>
        /// 宿主被拆掉后再不会有 LayoutUpdated 来纠正，必须在这里退订并撤引用。
        ///
        /// 【来源守卫】<c>Loaded</c> / <c>Unloaded</c> 都是 Direct 路由事件（实测：本层子元素反复
        /// <c>Visibility = Collapsed</c> 不会让这条处理器点着），所以本处理器只会在本层自己真的被从树上
        /// 摘走时跑到。守卫留着当廉价保险：宿主把本层塞进会回收内容的容器时，不该把内部状态当成可继续。
        /// </summary>
        private void OnLayerUnloaded(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, this))
            {
                return;
            }

            Reset();
        }

        #endregion
    }
}

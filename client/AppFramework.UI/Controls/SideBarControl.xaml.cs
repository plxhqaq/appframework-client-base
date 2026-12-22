using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.UI.Controls.Models;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 自研 Ant Design 风格侧栏控件：用户信息区（含弹出操作菜单）+ 多级菜单 + 展开/收起宽度动画。
    /// 菜单数据由宿主 ViewModel 构建（含权限过滤），控件仅负责呈现与交互。
    ///
    /// 菜单搜索（本控件内完成，不改宿主的数据构建）：
    /// · 数据源天然只含当前用户可见菜单（宿主已按权限过滤），所以搜索不会溢出权限；
    ///   该不变式靠“宿主先过滤、再往节点上挂正文索引键”这条链路成立（见 <see cref="SideMenuNodeModel.PageTextKeys"/>），
    ///   不要把匹配改成绕过节点集合去反查全部页面类型 —— 那等于给无权限页面开了“能搜到就能跳”的后门；
    /// · 过滤不改 <see cref="SideMenuGroupModel.Items"/>，只重排 MatchedItems / IsMatched 等标志位，
    ///   所以选中态、导航命令参数、展开态均不受影响（用 CollectionView.Filter 会破坏 Items 同一实例与搜索态重排语义，已否决）；
    /// · 匹配范围 = 菜单标题 + 该页面的正文文案键（<see cref="SideMenuNodeModel.PageTextKeys"/>，由宿主扫各 View 的
    ///   BAML 得出并携带在模型上）；控件只看键列表取词比对，不自己建全局索引（索引属数据层职责，
    ///   且本控件拿不到页面类型与导航表）；拼音/多词/模糊匹配仍不做；
    /// · 跳转后的页内定位不在本控件内（由宿主遍历新页视觉树完成）；本控件只把“本次命中页序列”按显示
    ///   顺序上抛（<see cref="MatchedPageKeysChanged"/>），供宿主做“本页走完自动跳下一个命中页”；
    /// · 页面文案索引在宿主那边后台构建，期间 <see cref="IsSearchIndexLoading"/> 为真：搜索框只转圈、
    ///   不过滤（见 <see cref="ApplyFilter"/> 入口的守卫），建完由宿主抬 <see cref="FilterRevision"/> 补跑一次。
    /// </summary>
    public partial class SideBarControl : UserControl
    {
        /// <summary>搜索输入合并时长（毫秒）：中文输入法逐字上屏时避免整表反复重排</summary>
        private const int SearchDebounceMilliseconds = 180;

        /// <summary>副标题最长字数：侧栏内容区约 176px，整句页面文案会撑成多行，先按字符数截断再交给 TextTrimming</summary>
        private const int MaxSubtitleLength = 18;

        private readonly DispatcherTimer _searchDebounceTimer;

        /// <summary>进入搜索态前各分组的手动展开态（组 Key → IsExpanded），清空关键词后原样还原</summary>
        private readonly Dictionary<string, bool> _userExpandedStates = [];

        /// <summary>语言键 → 当前语言文案的取值缓存：逐字输入时同一批键会被反复比对，不必每个字都回语言管理器取一趟资源</summary>
        private readonly Dictionary<string, string> _textCache = new(StringComparer.Ordinal);

        /// <summary>取值缓存对应的语言文化名：切语言后缓存里的文案全作废，按文化名比对发现变化即整体清空（索引本身不需重建）</summary>
        private string _textCacheCultureName = string.Empty;

        public SideBarControl()
        {
            InitializeComponent();

            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds) };
            _searchDebounceTimer.Tick += OnSearchDebounceTick;
            // 脱离视觉树时不能丢弃待触发的过滤（那一次输入就静默失效），故先停表再立即结算一次
            Unloaded += (_, _) =>
            {
                if (_searchDebounceTimer.IsEnabled)
                {
                    _searchDebounceTimer.Stop();
                    ApplyFilter();
                }
            };
        }

        #region 依赖属性定义

        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
            "ItemsSource", typeof(IEnumerable), typeof(SideBarControl), new PropertyMetadata(null, OnItemsSourceChanged));

        public static readonly DependencyProperty SelectCommandProperty = DependencyProperty.Register(
            "SelectCommand", typeof(ICommand), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty IsLoggedInProperty = DependencyProperty.Register(
            "IsLoggedIn", typeof(bool), typeof(SideBarControl), new PropertyMetadata(false));

        public static readonly DependencyProperty CurrentUserNameProperty = DependencyProperty.Register(
            "CurrentUserName", typeof(string), typeof(SideBarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty CurrentUserRoleProperty = DependencyProperty.Register(
            "CurrentUserRole", typeof(string), typeof(SideBarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty AvatarProperty = DependencyProperty.Register(
            "Avatar", typeof(string), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty LoginCommandProperty = DependencyProperty.Register(
            "LoginCommand", typeof(ICommand), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty UserLoginSettingCommandProperty = DependencyProperty.Register(
            "UserLoginSettingCommand", typeof(ICommand), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty SwitchUserCommandProperty = DependencyProperty.Register(
            "SwitchUserCommand", typeof(ICommand), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty LogoutCommandProperty = DependencyProperty.Register(
            "LogoutCommand", typeof(ICommand), typeof(SideBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
            nameof(SearchText), typeof(string), typeof(SideBarControl),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSearchTextChanged));

        /// <summary>宿主侧页面文案索引仍在后台构建：true 时只转圈不过滤，建完再看 <see cref="FilterRevision"/></summary>
        public static readonly DependencyProperty IsSearchIndexLoadingProperty = DependencyProperty.Register(
            nameof(IsSearchIndexLoading), typeof(bool), typeof(SideBarControl),
            new PropertyMetadata(false, OnIsSearchIndexLoadingChanged));

        /// <summary>索引就绪版本号：值一变就重跑一次过滤（关键词没变时绑定不会触发别的回调，这是唯一的补跑入口）</summary>
        public static readonly DependencyProperty FilterRevisionProperty = DependencyProperty.Register(
            nameof(FilterRevision), typeof(int), typeof(SideBarControl),
            new PropertyMetadata(0, OnFilterRevisionChanged));

        #endregion

        #region 属性访问器

        /// <summary>菜单分组集合（SideMenuGroupModel 列表，由 ViewModel 构建）</summary>
        public IEnumerable? ItemsSource
        {
            get { return (IEnumerable?)GetValue(ItemsSourceProperty); }
            set { SetValue(ItemsSourceProperty, value); }
        }

        /// <summary>菜单选择命令，参数为页面键（string）</summary>
        public ICommand? SelectCommand
        {
            get { return (ICommand?)GetValue(SelectCommandProperty); }
            set { SetValue(SelectCommandProperty, value); }
        }

        /// <summary>是否已登录（未登录时菜单区隐藏、用户区显示登录提示）</summary>
        public bool IsLoggedIn
        {
            get { return (bool)GetValue(IsLoggedInProperty); }
            set { SetValue(IsLoggedInProperty, value); }
        }

        /// <summary>当前用户名</summary>
        public string? CurrentUserName
        {
            get { return (string?)GetValue(CurrentUserNameProperty); }
            set { SetValue(CurrentUserNameProperty, value); }
        }

        /// <summary>当前用户角色名</summary>
        public string? CurrentUserRole
        {
            get { return (string?)GetValue(CurrentUserRoleProperty); }
            set { SetValue(CurrentUserRoleProperty, value); }
        }

        /// <summary>头像（GUID / 路径 / URL，与 AvatarControl 语义一致）</summary>
        public string? Avatar
        {
            get { return (string?)GetValue(AvatarProperty); }
            set { SetValue(AvatarProperty, value); }
        }

        /// <summary>未登录时点击用户行执行的登录命令</summary>
        public ICommand? LoginCommand
        {
            get { return (ICommand?)GetValue(LoginCommandProperty); }
            set { SetValue(LoginCommandProperty, value); }
        }

        /// <summary>弹出菜单 - 用户登录设置命令</summary>
        public ICommand? UserLoginSettingCommand
        {
            get { return (ICommand?)GetValue(UserLoginSettingCommandProperty); }
            set { SetValue(UserLoginSettingCommandProperty, value); }
        }

        /// <summary>弹出菜单 - 切换用户命令</summary>
        public ICommand? SwitchUserCommand
        {
            get { return (ICommand?)GetValue(SwitchUserCommandProperty); }
            set { SetValue(SwitchUserCommandProperty, value); }
        }

        /// <summary>弹出菜单 - 注销命令</summary>
        public ICommand? LogoutCommand
        {
            get { return (ICommand?)GetValue(LogoutCommandProperty); }
            set { SetValue(LogoutCommandProperty, value); }
        }

        /// <summary>
        /// 菜单搜索关键词（与 <see cref="SearchBoxControl"/> 双向绑定，空串 = 非搜索态）。
        /// 宿主（MainViewModel）只做透传：跳转后保留搜索态，用户可继续点下一个结果。
        /// </summary>
        public string SearchText
        {
            // 兼容宿主绑入 null（依赖属性允许引用类型存 null）：本控件内部一律按空串处理，免得到处判空
            get { return (string)(GetValue(SearchTextProperty) ?? string.Empty); }
            set { SetValue(SearchTextProperty, value); }
        }

        /// <summary>宿主是否还在后台构建页面文案索引（true 时搜索框显示加载圈且暂不过滤）</summary>
        public bool IsSearchIndexLoading
        {
            get { return (bool)GetValue(IsSearchIndexLoadingProperty); }
            set { SetValue(IsSearchIndexLoadingProperty, value); }
        }

        /// <summary>宿主索引就绪的版本号，由宿主单向绑入</summary>
        public int FilterRevision
        {
            get { return (int)GetValue(FilterRevisionProperty); }
            set { SetValue(FilterRevisionProperty, value); }
        }

        #endregion

        #region 搜索事件

        /// <summary>
        /// 本次搜索的命中页键序列（按菜单显示顺序）变化：空关键词或全不命中时为空表。
        /// 用事件而不是集合依赖属性：集合走双向绑定会踩“实例被替换后旧订阅/旧选中失效”的老坑。
        /// </summary>
        public event Action<IReadOnlyList<string>>? MatchedPageKeysChanged;

        #endregion

        #region 菜单搜索与过滤

        /// <summary>加载态变了：把状态透传给内部搜索框（它只负责把右端指示图标换成加载圈）</summary>
        private static void OnIsSearchIndexLoadingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            SideBarControl bar = (SideBarControl)d;

            if (bar.MenuSearchBox is { } searchBox)
            {
                searchBox.IsLoading = bar.IsSearchIndexLoading;
            }
        }

        /// <summary>索引就绪：把这个被挡在守卫外的关键词再结算一次</summary>
        private static void OnFilterRevisionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SideBarControl)d).RestartSearchDebounce();
        }

        private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            SideBarControl bar = (SideBarControl)d;

            if (e.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= bar.MenuCollection_Changed;
            }
            if (e.NewValue is INotifyCollectionChanged newCollection)
            {
                newCollection.CollectionChanged += bar.MenuCollection_Changed;
            }

            bar.ApplyFilter();
        }

        /// <summary>
        /// 菜单集合内容变化（登录/权限/语言变化后宿主重建菜单）：重新结算一次过滤。
        /// 集合实例全程唯一（ObservableCollection 被 Clear 后重填），所以不能只靠属性变化回调发现重建；
        /// 新组对象的默认状态是“全量显示”，不补这一步会让搜索态在重建后静默失效。
        /// </summary>
        private void MenuCollection_Changed(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RestartSearchDebounce();
        }

        private static void OnSearchTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            SideBarControl bar = (SideBarControl)d;

            // 清空（含点清空叉）立即恢复全量：还原展开态很轻，不该再等一个防抖周期；逐字输入才合并
            if (string.IsNullOrWhiteSpace(bar.SearchText))
            {
                bar._searchDebounceTimer.Stop();
                bar.ApplyFilter();
            }
            else
            {
                bar.RestartSearchDebounce();
            }
        }

        private void OnSearchDebounceTick(object? sender, EventArgs e)
        {
            _searchDebounceTimer.Stop();
            ApplyFilter();
        }

        private void RestartSearchDebounce()
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        /// <summary>
        /// 按当前关键词重算各分组的显示集合与显示状态（纯字符串子串匹配，不改 <see cref="SideMenuGroupModel.Items"/> 实例）。
        /// 规则：组标题命中 → 该组全部子项入选；否则子项按“标题命中 或 页面正文命中”入选（所属组自动展开）；
        /// 两者都不命中 → 整组隐藏。副标题优先给命中的页面文案，只命中标题/整组入选时给组名。
        /// 两个不得改坏的口径：
        /// · 索引还在后台建时直接返回（列表保持全量、只转圈），“索引完成后再执行搜索”就挂在这条守卫上；
        /// · 顺手把命中页序列按菜单顺序上抛，供宿主做命中页之间的上一条/下一条。
        /// </summary>
        private void ApplyFilter()
        {
            string keyword = SearchText.Trim();
            IEnumerable? source = ItemsSource;

            if (keyword.Length == 0)
            {
                foreach (SideMenuGroupModel group in EnumerateGroups(source))
                {
                    // 未进过搜索态的分组本就是全量显示，跳过可免一次无意义的全表属性通知
                    if (!group.IsSearching)
                    {
                        continue;
                    }

                    if (_userExpandedStates.TryGetValue(group.Key, out bool expanded))
                    {
                        group.IsExpanded = expanded;
                    }

                    group.IsSearching = false;
                    group.IsMatched = true;
                    // 非搜索态指回 Items 同一实例（引用未变则不通知、不重建子项容器）
                    group.MatchedItems = group.Items;
                    foreach (SideMenuNodeModel item in group.Items)
                    {
                        item.SearchSubtitle = string.Empty;
                    }
                }

                _userExpandedStates.Clear();
                NoMatchHint.Visibility = Visibility.Collapsed;
                MatchedPageKeysChanged?.Invoke([]);
                return;
            }

            // 页面文案索引还在后台建：此刻过滤只能按标题命中，结果与建完之后不一致，
            // 不如整批不做（搜索框在转圈），等宿主抬 FilterRevision 再一次性出结果
            if (IsSearchIndexLoading)
            {
                return;
            }

            bool anyMatched = false;
            List<string> matchedPageKeys = [];
            foreach (SideMenuGroupModel group in EnumerateGroups(source))
            {
                // TryAdd：只记进入本次搜索前的展开态；搜索期间的自动展开不得覆盖用户手动状态
                _userExpandedStates.TryAdd(group.Key, group.IsExpanded);

                bool groupHeaderMatched = ContainsKeyword(group.Header, keyword);
                // 命中项 → 命中的页面文案（没有则为 null）：一次算完，下面分配副标题时不再重查
                Dictionary<SideMenuNodeModel, string?> hits = new();
                foreach (SideMenuNodeModel item in group.Items)
                {
                    bool titleMatched = ContainsKeyword(item.Header, keyword);
                    // 标题（或整组）已命中就不用再取页面文案：省一次资源取值，也让副标题回到组名
                    string? pageText = groupHeaderMatched || titleMatched ? null : MatchedPageText(item, keyword);
                    if (groupHeaderMatched || titleMatched || pageText is not null)
                    {
                        hits[item] = pageText;
                    }
                }

                List<SideMenuNodeModel> matched = hits.Keys.ToList();

                // 命中页序列按菜单显示顺序追加：跨页“下一条”就沿这个顺序走（与用户在侧栏看到的上下关系一致）
                foreach (SideMenuNodeModel item in matched)
                {
                    if (!string.IsNullOrEmpty(item.Key))
                    {
                        matchedPageKeys.Add(item.Key);
                    }
                }

                group.IsSearching = true;
                group.IsMatched = matched.Count > 0;
                group.MatchedItems = matched;
                foreach (SideMenuNodeModel item in group.Items)
                {
                    if (!hits.TryGetValue(item, out string? matchedPageText))
                    {
                        // 未命中项必须显式清空，否则残留上一次搜索的副标题
                        item.SearchSubtitle = string.Empty;
                        continue;
                    }

                    // 副标题优先给“这页里含该词的那句正文”（比组名更能说明为何命中），拿不到时退回所属组名
                    item.SearchSubtitle = matchedPageText is null ? group.Header : FormatSubtitle(matchedPageText);
                }

                if (group.IsMatched)
                {
                    group.IsExpanded = true;
                    anyMatched = true;
                }
            }

            NoMatchHint.Visibility = anyMatched ? Visibility.Collapsed : Visibility.Visible;
            MatchedPageKeysChanged?.Invoke(matchedPageKeys);
        }

        private static IEnumerable<SideMenuGroupModel> EnumerateGroups(IEnumerable? source)
        {
            return source?.OfType<SideMenuGroupModel>().ToList() ?? [];
        }

        private static bool ContainsKeyword(string? text, string keyword)
        {
            return text is not null && text.IndexOf(keyword, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        /// <summary>
        /// 在该页面的文案键里找第一个“当前语言文案含关键词”的键，返回那句文案（拿不到返回 null）。
        /// 值在这里才取，而不是把文案存进索引：切语言后同一键自动是新文案，索引不需重建。
        /// 取到的值进一层按文化失效的缓存：逐字输入会把同一批键反复比对，那是这段的主要开销。
        /// </summary>
        private string? MatchedPageText(SideMenuNodeModel item, string keyword)
        {
            IReadOnlyList<string> keys = item.PageTextKeys;
            if (keys.Count == 0)
            {
                return null;
            }

            string cultureName = LanguageManager.CurrentCulture.Name;
            if (!string.Equals(_textCacheCultureName, cultureName, StringComparison.Ordinal))
            {
                _textCache.Clear();
                _textCacheCultureName = cultureName;
            }

            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                if (!_textCache.TryGetValue(key, out string? text))
                {
                    text = LanguageManager.Instance[key];
                    _textCache[key] = text;
                }

                if (ContainsKeyword(text, keyword))
                {
                    return text;
                }
            }

            return null;
        }

        /// <summary>副标题加工：页面文案常是多行长句，先压成单行再截断（尾部省略号，控件第二行只有一行高）</summary>
        private static string FormatSubtitle(string text)
        {
            string singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return singleLine.Length <= MaxSubtitleLength
                ? singleLine
                : string.Concat(singleLine.AsSpan(0, MaxSubtitleLength), "…");
        }

        #endregion

        #region 用户区事件处理

        private void UserRowButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsLoggedIn)
            {
                // 已有切换/注销快捷按钮，二级菜单取消：点头像行直达用户管理（原弹层首项动作）。
                ExecuteCommand(UserLoginSettingCommand);
            }
            else
            {
                ExecuteCommand(LoginCommand);
            }
        }

        private static void ExecuteCommand(ICommand? command)
        {
            if (command is not null && command.CanExecute(null))
            {
                command.Execute(null);
            }
        }

        #endregion
    }
}

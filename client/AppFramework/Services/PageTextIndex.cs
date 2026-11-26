using System.Collections;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.UI.Controls;
using AppFramework.ViewModels;

namespace AppFramework.Services
{
    /// <summary>
    /// 全站页面文案索引：算出「每个菜单页面上会出现哪些语言资源键」，供侧栏搜索按页面正文搜索
    /// （命中页面 → 点结果导航 → 页内定位并画命中标记，后半段由 <see cref="TextMatchLocator"/> 完成）。
    ///
    /// 为什么扫「键名」而不是扫「文案值」：界面文字一律写成 <c>LanguageManager.Instance[KEY]</c>，
    /// 键名因此固化在各 View 编译进程序集的 BAML 里；扫键名有两个好处 ——
    /// ① 不需要给任何页面打标签或登记，新页面进菜单即进索引；
    /// ② 值在命中那一刻才按当前语言取，切语言不会留下过期索引。
    ///
    /// 组合页会嵌自研子控件（主页嵌 StationView/DeviceCard 等），子控件的键不在宿主 BAML 里，
    /// 故再按「页面 BAML 中出现的自研控件类型名」做一层传递合并（深度上限 <see cref="MaxComposeDepth"/>，
    /// 带环路保护）。
    ///
    /// 已知覆盖边界（有意不追求完备）：
    /// · 只在 C#/VM 里取的词（提示语、动态拼接文案、表格里的业务数据）不在 BAML 里，搜不到；
    /// · 索引只归属到「页面」，不归属到元素；具体位置在跳转后按关键词遍历视觉树去定位。
    ///
    /// 不索引什么（防误报，需求明确）：
    /// · 弹窗页：任何 <see cref="Window"/> 派生类（含 hc:Window，如节点/范围编辑窗口）都不进组件表；
    /// · 二级页：带 <see cref="SearchContentExcludedAttribute"/> 的类型既不贡献自己的键，也不被宿主合并；
    ///   同屏可见的内嵌控件（主页的工位卡片、设置页底部操作栏等）不在此列，仍可搜。
    /// · 页面 XAML 里就地写的 <c>&lt;Popup&gt;</c> 内容无法从 BAML 区分（字符串表与元素无位置对应）；
    ///   本工程业务页目前零处 Popup 声明，若将来要在弹窗里放文案，把它做成独立控件并标排除特性。
    ///
    /// 整体是增强功能：任何一步取不到都只当"这页没文案可搜"，绝不让搜索或启动抛。
    ///
    /// 线程口径：本类不碰 <see cref="System.Windows.Application"/>、不碰 Dispatcher，因此 <see cref="Build"/>
    /// 可以整段放到后台线程跑（首次搜索时才跑，见 MainViewModel.EnsurePageTextIndexAsync）。
    /// 代价是取 BAML 字节得绕开 pack URI，改直读程序集里嵌的 <c>&lt;程序集名&gt;.g.resources</c>（见 <see cref="BamlSource"/>）。
    /// 一次性扫全程序集的 BAML 只为把取字节移出 UI 线程，命中范围仍由调用方传进来的节点集合决定（不得当成反查表用）。
    /// </summary>
    public sealed class PageTextIndex
    {
        /// <summary>自研子控件传递合并的最大深度（页面 → 子控件 → 子子控件…）</summary>
        private const int MaxComposeDepth = 3;

        /// <summary>导航键 → 该页面（含组合进来的子控件）用到的语言资源键，按键的字符序</summary>
        private readonly Dictionary<string, IReadOnlyList<string>> _keysByMenuKey;

        private PageTextIndex(Dictionary<string, IReadOnlyList<string>> keysByMenuKey)
        {
            _keysByMenuKey = keysByMenuKey;
        }

        /// <summary>取某个页面的文案键；未参与索引（如无对应页面的导航键）时给空集合</summary>
        public IReadOnlyList<string> GetKeys(string menuKey)
        {
            return _keysByMenuKey.TryGetValue(menuKey, out IReadOnlyList<string>? keys) ? keys : [];
        }

        /// <summary>
        /// 建索引。一次性开销（读几十份 BAML + 扫字节），由调用方在用户真正搜索时才做，且应放后台线程
        /// （本方法不依赖 UI 线程，见类注释的线程口径）。
        ///
        /// 权限不变式（不得改坏）：本方法返回的键只用来往「宿主已经按权限过滤过的菜单节点」上挂
        /// （见 MainViewModel.EnsurePageTextIndex / AddMenuGroup），不得改成直接遍历 <c>MenuPageTypes</c> 全表
        /// 做反查 —— 那等于给无权限页面开了一条“能搜到就能跳”的后门。
        /// </summary>
        /// <param name="pagesByMenuKey">导航键 → 页面类型；必须是"导航真正会用到的那张表"，否则索引与跳转对不上</param>
        public static PageTextIndex Build(IReadOnlyDictionary<string, Type> pagesByMenuKey)
        {
            IReadOnlyList<string> allKeys = LanguageManager.Instance.GetResourceKeys();
            HashSet<string> allKeySet = new(allKeys, StringComparer.Ordinal);
            Dictionary<string, Type> componentTypes = BuildComponentTypeMap();

            // 每个类型的 BAML 只解析一次：多个页面会共用同一个子控件
            BamlSource bamlSource = new();
            Dictionary<Type, PageTokens> tokenCache = new();
            Dictionary<string, IReadOnlyList<string>> keysByMenuKey = new(pagesByMenuKey.Count);

            foreach ((string menuKey, Type viewType) in pagesByMenuKey)
            {
                List<string> ordered = [];
                HashSet<string> seen = new(StringComparer.Ordinal);
                CollectKeys(viewType, allKeys, allKeySet, componentTypes, bamlSource, tokenCache, ordered, seen, new HashSet<Type>(), 0);
                keysByMenuKey[menuKey] = ordered;
            }

            return new PageTextIndex(keysByMenuKey);
        }

        private static void CollectKeys(
            Type type,
            IReadOnlyList<string> allKeys,
            HashSet<string> allKeySet,
            Dictionary<string, Type> componentTypes,
            BamlSource bamlSource,
            Dictionary<Type, PageTokens> tokenCache,
            List<string> ordered,
            HashSet<string> seen,
            HashSet<Type> visited,
            int depth)
        {
            // visited 同时承担环路保护：A 嵌 B、B 又引用 A 时不会无限递归
            if (depth > MaxComposeDepth || IsExcluded(type) || !visited.Add(type))
            {
                return;
            }

            PageTokens tokens = GetTokens(type, allKeys, allKeySet, componentTypes, bamlSource, tokenCache);

            foreach (string key in tokens.LanguageKeys)
            {
                if (seen.Add(key))
                {
                    ordered.Add(key);
                }
            }

            if (depth == MaxComposeDepth)
            {
                return;
            }

            foreach (Type embedded in tokens.EmbeddedTypes)
            {
                CollectKeys(embedded, allKeys, allKeySet, componentTypes, bamlSource, tokenCache, ordered, seen, visited, depth + 1);
            }
        }

        private static PageTokens GetTokens(
            Type type,
            IReadOnlyList<string> allKeys,
            HashSet<string> allKeySet,
            Dictionary<string, Type> componentTypes,
            BamlSource bamlSource,
            Dictionary<Type, PageTokens> tokenCache)
        {
            if (tokenCache.TryGetValue(type, out PageTokens? cached))
            {
                return cached;
            }

            PageTokens parsed;
            byte[]? baml = bamlSource.Read(type);
            if (baml is null)
            {
                parsed = PageTokens.Empty;
            }
            else
            {
                HashSet<string> identifiers = ExtractIdentifierTokens(baml);

                // 语言键按调用方给定的顺序（已按字符序排过，同前缀的键天然聚在一起）输出，而不是按 BAML 里出现的先后
                List<string> languageKeys = [];
                foreach (string key in allKeys)
                {
                    if (identifiers.Contains(key))
                    {
                        languageKeys.Add(key);
                    }
                }

                List<Type> embedded = [];
                foreach (string token in identifiers)
                {
                    if (allKeySet.Contains(token))
                    {
                        continue;
                    }
                    if (componentTypes.TryGetValue(token, out Type? componentType) && componentType != type)
                    {
                        embedded.Add(componentType);
                    }
                }

                parsed = new PageTokens(languageKeys, embedded);
            }

            tokenCache[type] = parsed;
            return parsed;
        }

        /// <summary>
        /// 本程序集 + AppFramework.UI 里所有能作为元素嵌进 XAML 的自研类型（类型名 → 类型）。
        /// 只按类型名匹配，够用且零配置；同名时先注册者胜出（本工程无重名自研控件）。
        /// 弹窗（<see cref="Window"/> 派生，含 hc:Window）与标了 <see cref="SearchContentExcludedAttribute"/>
        /// 的二级页在这里就被剔除：它们不是“页面上看得见的文案”，算进索引只会造成跳过去找不到的误报。
        /// </summary>
        private static Dictionary<string, Type> BuildComponentTypeMap()
        {
            Dictionary<string, Type> map = new(StringComparer.Ordinal);

            foreach (Assembly assembly in new[] { typeof(MainViewModel).Assembly, typeof(SideBarControl).Assembly })
            {
                foreach (Type type in GetLoadableTypes(assembly))
                {
                    if (type.IsClass && !type.IsAbstract && typeof(FrameworkElement).IsAssignableFrom(type)
                        && !typeof(Window).IsAssignableFrom(type) && !IsExcluded(type))
                    {
                        map.TryAdd(type.Name, type);
                    }
                }
            }

            return map;
        }

        /// <summary>是否被显式标为“不参与内容搜索”（二级页/弹窗类）；取特性失败时一视同仁不剔除，宁多报不报错</summary>
        private static bool IsExcluded(Type type)
        {
            try
            {
                return type.GetCustomAttributes(typeof(SearchContentExcludedAttribute), inherit: true).Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // 有依赖加载不全时只取能取到的：索引宁可少几页，也不该把搜索整个弄没
                return ex.Types.Where(type => type is not null)!;
            }
        }

        /// <summary>候选资源后缀：Page 编译后在程序集里是 <c>.baml</c>（不是 .xaml），
        /// 保留 .xaml 作为回退，给那些把 XAML 原文当 Resource 直接嵌进去的工程（含以后改动打包方式的情况）</summary>
        private static readonly string[] SourceExtensions = ["baml", "xaml"];

        /// <summary>
        /// BAML 字节来源：按程序集一次性读出嵌在里面的 <c>&lt;程序集名&gt;.g.resources</c>（WPF 把 Page 的编译产物放这儿），
        /// 条目名是相对工程根的路径，实测形如 <c>view/archive/archivesettingview.baml</c>、<c>controls/apptoasthost.baml</c>。
        ///
        /// 为什么不走 pack URI + <c>Application.GetResourceStream</c>：那条路把资源存储挂在 Application 上、有 UI 线程亲和，
        /// 而索引要能在后台线程构建（否则首次搜索会把界面卡住）；换成直读 .resources 既不需要 Application，
        /// 也比逐类型各开一次流便宜（一个程序集只顺序读一遍）。
        /// 只在 Build 期间存活（局部实例），几 MB 的字节随构建结束一起释放。
        /// </summary>
        private sealed class BamlSource
        {
            // 条目名按不区分大小写比：WPF 写 .g.resources 时把路径整体小写，而本仓命名空间与目录一一对应，
            // 由类型推出来的路径只有大小写差异
            private readonly Dictionary<Assembly, Dictionary<string, byte[]>> _entriesByAssembly = new();

            /// <summary>取某个类型的编译产物字节；取不到返回 null（调用方按"这页没正文可搜"处理）</summary>
            public byte[]? Read(Type viewType)
            {
                Dictionary<string, byte[]> entries = LoadEntries(viewType.Assembly);

                foreach (string extension in SourceExtensions)
                {
                    string? path = ResolveEntryName(viewType, extension);
                    if (path is not null && entries.TryGetValue(path, out byte[]? bytes))
                    {
                        return bytes;
                    }
                }

                return null;
            }

            private Dictionary<string, byte[]> LoadEntries(Assembly assembly)
            {
                if (_entriesByAssembly.TryGetValue(assembly, out Dictionary<string, byte[]>? loaded))
                {
                    return loaded;
                }

                Dictionary<string, byte[]> map = new(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string containerName = (assembly.GetName().Name ?? string.Empty) + ".g.resources";
                    using Stream? container = assembly.GetManifestResourceStream(containerName);
                    if (container is not null)
                    {
                        // 条目值只在 reader 存活期间可读，故当场把字节抄进字典
                        using ResourceReader reader = new(container);
                        foreach (DictionaryEntry entry in reader)
                        {
                            if (entry.Key is not string name || !IsSourceEntry(name) || entry.Value is not Stream source)
                            {
                                continue;
                            }

                            using MemoryStream buffer = new();
                            source.CopyTo(buffer);
                            map[name] = buffer.ToArray();
                        }
                    }
                }
                catch (Exception)
                {
                    // 见类注释：读不到就什么也不索引，不让搜索或启动抛
                    map.Clear();
                }

                _entriesByAssembly[assembly] = map;
                return map;
            }

            private static bool IsSourceEntry(string name)
            {
                foreach (string extension in SourceExtensions)
                {
                    if (name.EndsWith('.' + extension, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>
            /// 由类型推出它在 <c>.g.resources</c> 里的条目名：本仓命名空间与目录一一对应、根命名空间即程序集名，
            /// 所以 <c>AppFramework.View.Archive.ArchiveSettingView</c> → <c>View/Archive/ArchiveSettingView.baml</c>。
            /// （与旧版拼 pack URI 的同一套推导，只是不再包上 <c>pack://application:,,,/程序集;component/</c> 前缀）
            /// </summary>
            private static string? ResolveEntryName(Type viewType, string extension)
            {
                string? typeNamespace = viewType.Namespace;
                string assemblyName = viewType.Assembly.GetName().Name ?? string.Empty;
                if (string.IsNullOrEmpty(typeNamespace) || string.IsNullOrEmpty(assemblyName))
                {
                    return null;
                }

                string root = assemblyName + ".";
                string relativeDirectory = typeNamespace.StartsWith(root, StringComparison.Ordinal)
                    ? typeNamespace[root.Length..].Replace('.', '/')
                    : string.Empty;

                return relativeDirectory.Length == 0
                    ? $"{viewType.Name}.{extension}"
                    : $"{relativeDirectory}/{viewType.Name}.{extension}";
            }
        }

        /// <summary>
        /// 从 BAML 字节里切出 ASCII 标识符片段。BAML 的字符串记录是 ASCII/UTF-8 存储（含
        /// <c>[ARC_ImportProfile]</c> 这类绑定路径与类型名），按「字母数字下划线」切段即可拿到候选名，
        /// 再与资源键、自研类型名做整段比对，因此不存在子串误命中。
        /// </summary>
        private static HashSet<string> ExtractIdentifierTokens(byte[] bytes)
        {
            HashSet<string> tokens = new(StringComparer.Ordinal);
            int start = -1;

            for (int i = 0; i <= bytes.Length; i++)
            {
                bool isPart = i < bytes.Length && IsIdentifierByte(bytes[i]);
                if (isPart)
                {
                    if (start < 0)
                    {
                        start = i;
                    }
                    continue;
                }

                if (start >= 0)
                {
                    // 资源键与类型名都以字母开头；纯数字/下划线开头的段直接丢
                    if (char.IsAsciiLetter((char)bytes[start]))
                    {
                        tokens.Add(System.Text.Encoding.ASCII.GetString(bytes, start, i - start));
                    }
                    start = -1;
                }
            }

            return tokens;
        }

        private static bool IsIdentifierByte(byte value)
        {
            return value == (byte)'_'
                || (value >= (byte)'0' && value <= (byte)'9')
                || (value >= (byte)'a' && value <= (byte)'z')
                || (value >= (byte)'A' && value <= (byte)'Z');
        }

        /// <summary>单个类型的 BAML 解析结果（一次性算好并缓存）</summary>
        private sealed record PageTokens(IReadOnlyList<string> LanguageKeys, IReadOnlyList<Type> EmbeddedTypes)
        {
            public static PageTokens Empty { get; } = new([], []);
        }
    }
}

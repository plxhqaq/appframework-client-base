using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Rendering.Panels
{
    /// <summary>
    /// 老程序整机工位面板模板（从老工程 <c>Form1.Designer.cs</c> 机械转录而来）。
    /// <para>
    /// 只描述几何与文字，不描述渲染方式：框架用真实 WinForms 控件离屏 <c>DrawToBitmap</c> 复刻，
    /// 因此模板里的字体族/字号必须硬编码（不读机器默认，避免字体漂移）。
    /// </para>
    /// </summary>
    /// <param name="Width">面板宽度（老程序单工位面板 631）</param>
    /// <param name="Height">面板高度（老程序 928）</param>
    /// <param name="BackColorHex">面板背景色（"#RRGGBB"）</param>
    /// <param name="FontFamily">默认字体族（元素未单独声明时使用）</param>
    /// <param name="Elements">顶层元素（按 z 序，先画的在下）</param>
    public sealed record StationPanelTemplate(
        int Width,
        int Height,
        string BackColorHex,
        string? FontFamily,
        IReadOnlyList<StationPanelElement> Elements)
    {
        /// <summary>图表占位元素类型（合成器在此处贴下图渲染出的位图）</summary>
        public const string ChartKind = "Chart";

        /// <summary>源图搬运元素类型（默认不在模板里；仅作无法离线复刻内容的降级手段）</summary>
        public const string BackdropKind = "SourceBackdrop";

        /// <summary>模板允许的元素类型（未知类型直接报错）</summary>
        public static IReadOnlySet<string> SupportedKinds { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // SunnyUI 控件（老程序工位界面用的就是这四个）：圆角按钮/输入框/下拉框的填充色、
            // 边框色、圆角只有同款控件才画得一模一样，用原生 WinForms 控件复刻永远「差一点」。
            "UILabel",
            "UIButton",
            "UITextBox",
            "UIComboBox",
            // 原生 WinForms 控件（颜色未定制的场合仍可用）
            "Label",
            "TextBox",
            "Button",
            "PictureBox",
            "Panel",
            "Border",
            ChartKind,
            BackdropKind
        };
    }

    /// <summary>
    /// 面板元素。
    /// </summary>
    /// <param name="Kind">元素类型：Label / TextBox / Button / PictureBox / Panel / Chart / Border / SourceBackdrop</param>
    /// <param name="Name">元素名（模板内唯一，便于排错）</param>
    /// <param name="X">左上角 X</param>
    /// <param name="Y">左上角 Y</param>
    /// <param name="Width">宽</param>
    /// <param name="Height">高</param>
    /// <param name="Text">文字；支持占位符 {SerialNumber} {RecordTime} {Station} {Archive} {Level} {Result} {ResultSummary}</param>
    /// <param name="FontFamily">字体族（null → 模板默认）</param>
    /// <param name="FontSize">字号（null → 系统默认）</param>
    /// <param name="Bold">是否加粗</param>
    /// <param name="ForeColorHex">前景色</param>
    /// <param name="BackColorHex">背景色</param>
    /// <param name="TextAlign">文字对齐（MiddleLeft / MiddleCenter / MiddleRight …）</param>
    /// <param name="BorderStyle">边框（None / FixedSingle / Fixed3D）</param>
    /// <param name="SourceBackdropX">Kind=SourceBackdrop 时取源图区域的 X</param>
    /// <param name="SourceBackdropY">Kind=SourceBackdrop 时取源图区域的 Y</param>
    /// <param name="Table">容器内是否画老程序的自绘表格：Detail（档案细节）/ Archive（测试项结果）</param>
    /// <param name="FillColorHex">SunnyUI 控件的填充色（UIComboBox.FillColor / UILabel.BackColor）</param>
    /// <param name="RectColorHex">SunnyUI 控件的边框色（UITextBox/UIComboBox.RectColor）</param>
    /// <param name="RadiusSides">SunnyUI 圆角边（None / All / TopLeft …；null = 控件默认全圆角）</param>
    /// <param name="Padding">控件内边距（"5" 或 "0,0,30,2"；null = 控件默认）</param>
    /// <param name="ImageResource">Kind=PictureBox 时贴的内嵌图片名（老程序 Properties.Resources 里的图）</param>
    /// <param name="Children">子元素（Kind=Panel 时生效）</param>
    public sealed record StationPanelElement(
        string Kind,
        string Name,
        int X,
        int Y,
        int Width,
        int Height,
        string? Text = null,
        string? FontFamily = null,
        float? FontSize = null,
        bool? Bold = null,
        string? ForeColorHex = null,
        string? BackColorHex = null,
        string? TextAlign = null,
        string? BorderStyle = null,
        int? SourceBackdropX = null,
        int? SourceBackdropY = null,
        string? Table = null,
        string? FillColorHex = null,
        string? RectColorHex = null,
        string? RadiusSides = null,
        string? Padding = null,
        string? ImageResource = null,
        IReadOnlyList<StationPanelElement>? Children = null)
    {
        /// <summary>是否已声明为「搬运源图局部」（默认关闭的降级手段）</summary>
        public bool IsSourceBackdrop => string.Equals(Kind, StationPanelTemplate.BackdropKind, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 老程序自绘表格的列定义（逐字段转录自老工程 <c>ControlSourceInfoDataAccess.ResetControlSourceInfo()</c>）。
    /// <para>
    /// 老程序的表格不是 DataGridView，而是 <c>RedrawingPanelUtils</c> 把每个单元格画成一个
    /// <c>UILabel</c>：表头行在 y=0，数据行从 y=前一列高-1 开始，逐列累加 <c>宽-1</c>。
    /// 列宽/字号/颜色/对齐是现场可编辑的配置（DefaultPath.*JsonPath），这里锁的是出厂默认值
    /// —— 出厂值算出来的总宽与老程序容器尺寸完全吻合（413 / 624），可验证未抄错。
    /// </para>
    /// </summary>
    /// <param name="Key">映射名（老程序 MappingRowName）</param>
    /// <param name="Header">表头文字（老程序 Text）</param>
    /// <param name="Width">列宽</param>
    /// <param name="Height">行高</param>
    /// <param name="Visible">是否可见（不可见列不占位）</param>
    public sealed record StationPanelTableColumn(
        string Key,
        string Header,
        int Width,
        int Height,
        bool Visible = true);

    /// <summary>
    /// 老程序两张自绘表格的列定义常量（表格字体统一宋体 15、深灰 #303030、居中、FixedSingle 边框）。
    /// </summary>
    public static class StationPanelTables
    {
        /// <summary>Detail 表：档案细节（SN + 序号），对应老程序 panel_detail_1/2/3（413×62）</summary>
        public const string DetailKind = "Detail";

        /// <summary>Archive 表：测试项结果（No./测试名称/扭矩/角度/等级/判断），对应 panel_archive_1/2/3（624×399）</summary>
        public const string ArchiveKind = "Archive";

        /// <summary>表格统一字体族（老程序全部用宋体）</summary>
        public const string FontFamily = "宋体";

        /// <summary>表格统一字号（老程序 Font_Size = 15）</summary>
        public const float FontSize = 15f;

        /// <summary>表格文字色（老程序 ForeColor = 48,48,48）</summary>
        public const string ForeColorHex = "#303030";

        /// <summary>
        /// Detail 表列（出厂配置里只有「产品序列号 334×31」与「序号 80×31」可见，其余列 IsVisible=false；
        /// 334+80-1 = 413 = 老程序 panel_detail 宽，可用于校对转录）。
        /// </summary>
        public static IReadOnlyList<StationPanelTableColumn> Detail { get; } =
        [
            new("detailLabel_arcschemecode_", "产品序列号", 334, 31),
            new("detailLabel_repeatnum_", "序号", 80, 31),
        ];

        /// <summary>
        /// Archive 表列（可见列 70+199+90+90+90+90-5 = 624 = 老程序 panel_archive 宽）。
        /// 上限/下限两列出厂隐藏，保留在表里以便将来配置成可见时列序不乱。
        /// </summary>
        public static IReadOnlyList<StationPanelTableColumn> Archive { get; } =
        [
            new("archiveLabel_no_", "No.", 70, 40),
            new("archiveLabel_la_", "测试名称", 199, 40),
            new("archiveLabel_top_", "上限", 80, 40, Visible: false),
            new("archiveLabel_low_", "下限", 80, 40, Visible: false),
            new("archiveLabel_tor_", "扭矩", 90, 40),
            new("archiveLabel_deg_", "角度", 90, 40),
            new("archiveLabel_level_", "等级", 90, 40),
            new("archiveLabel_ng_", "判断", 90, 40),
        ];
    }

    /// <summary>
    /// 模板解析与占位符替换。
    /// </summary>
    public static class StationPanelTemplateParser
    {
        /// <summary>模板默认字体族（老程序工位界面全部用宋体；模板未声明 FontFamily 时兜底）</summary>
        public const string DefaultFontFamily = "宋体";

        /// <summary>
        /// 解析模板 JSON。
        /// </summary>
        /// <param name="json">模板原文</param>
        /// <exception cref="InvalidDataException">JSON 非法、尺寸非法或含未知 <c>Kind</c></exception>
        public static StationPanelTemplate Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("面板模板 JSON 为空。");
            }

            StationPanelTemplate? template;
            try
            {
                template = JsonSerializer.Deserialize<StationPanelTemplate>(json, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"面板模板 JSON 解析失败：{ex.Message}", ex);
            }

            if (template is null)
            {
                throw new InvalidDataException("面板模板解析结果为空。");
            }

            if (template.Width <= 0 || template.Height <= 0)
            {
                throw new InvalidDataException($"面板模板尺寸非法：{template.Width}×{template.Height}。");
            }

            ValidateElements(template.Elements);
            return template;
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>模板缓存容量上限（同一进程只会用到几个模块的模板，留 8 个足够）</summary>
        private const int TemplateCacheCapacity = 8;

        /// <summary>
        /// 已解析模板的缓存（键 = 模板 JSON 原文）。
        /// <para>
        /// 批量导出每一条明细都会走一次 <see cref="Parse"/>，而同一模块的模板 JSON 完全一样；
        /// 反序列化本身不贵但每条都要做，几百条时也能看出开销。模板是纯数据、不可变，可安全共享。
        /// </para>
        /// </summary>
        private static readonly ConcurrentDictionary<string, StationPanelTemplate> TemplateCache = new(StringComparer.Ordinal);

        /// <summary>
        /// 解析模板（同一份 JSON 只解析一次，命中进程内缓存）。
        /// 解析失败不入缓存（下次还会重新报错，便于用户改完模板后重试）。
        /// </summary>
        /// <param name="json">模板原文</param>
        /// <exception cref="InvalidDataException">JSON 非法、尺寸非法或含未知 <c>Kind</c></exception>
        public static StationPanelTemplate ParseCached(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("面板模板 JSON 为空。");
            }

            if (TemplateCache.TryGetValue(json, out StationPanelTemplate? cached))
            {
                return cached;
            }

            StationPanelTemplate template = Parse(json);

            // 容量上限：超了移除最早插入的一项（模板数量天然很少，不需要严格 LRU）
            if (TemplateCache.Count >= TemplateCacheCapacity)
            {
                string? oldest = TemplateCache.Keys.FirstOrDefault();
                if (oldest is not null)
                {
                    TemplateCache.TryRemove(oldest, out _);
                }
            }

            TemplateCache[json] = template;
            return template;
        }

        /// <summary>
        /// 递归校验元素类型：未知 <c>Kind</c> 直接失败（模板错就早失败，不画残缺面板）。
        /// </summary>
        private static void ValidateElements(IReadOnlyList<StationPanelElement>? elements)
        {
            foreach (StationPanelElement element in elements ?? [])
            {
                if (!StationPanelTemplate.SupportedKinds.Contains(element.Kind))
                {
                    throw new InvalidDataException(
                        $"面板模板含未知元素类型 Kind=\"{element.Kind}\"（元素 {element.Name}）；允许值：{string.Join(", ", StationPanelTemplate.SupportedKinds)}。");
                }

                ValidateElements(element.Children);
            }
        }
    }

    /// <summary>
    /// 占位符替换（单遍扫描 + StringBuilder；未知占位符原样保留并记 warning）。
    /// </summary>
    public static class StationPanelText
    {
        /// <summary>按占位符表替换</summary>
        /// <param name="template">含占位符的文本</param>
        /// <param name="values">占位符值（键不含大括号）</param>
        /// <param name="warnings">未知占位符收集器（可为 null）</param>
        public static string Substitute(string? template, IReadOnlyDictionary<string, string> values, IList<string>? warnings)
        {
            if (string.IsNullOrEmpty(template) || template.IndexOf('{') < 0)
            {
                return template ?? string.Empty;
            }

            StringBuilder builder = new(template.Length);
            int index = 0;
            while (index < template.Length)
            {
                char current = template[index];
                if (current != '{')
                {
                    builder.Append(current);
                    index++;
                    continue;
                }

                int close = template.IndexOf('}', index + 1);
                if (close < 0)
                {
                    builder.Append(template, index, template.Length - index);
                    break;
                }

                string key = template[(index + 1)..close];
                if (values.TryGetValue(key, out string? value))
                {
                    builder.Append(value);
                }
                else
                {
                    // 未知占位符原样保留，便于在产出的图上一眼看出模板笔误
                    builder.Append(template, index, close - index + 1);
                    warnings?.Add(string.Format(
                        CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_BatchWarnPanelPlaceholderFormat"],
                        key));
                }

                index = close + 1;
            }

            return builder.ToString();
        }

        /// <summary>
        /// 用该条明细的测试信息组装占位符表。
        /// </summary>
        /// <param name="caseInfo">该条明细测试信息</param>
        /// <param name="payload">持久化载荷（结果/等级）</param>
        public static Dictionary<string, string> BuildValues(CaseRecord caseInfo, PersistencePayload payload)
        {
            ArgumentNullException.ThrowIfNull(caseInfo);
            ArgumentNullException.ThrowIfNull(payload);

            string result = payload.OverallOk
                ? LanguageManager.Instance["PRV_BatchResultOk"]
                : LanguageManager.Instance["PRV_BatchResultNg"];
            string summary = string.IsNullOrWhiteSpace(payload.OverallLevel) ? result : payload.OverallLevel!;

            // 等级标签颜色：老程序取命中分级的 LevelShowForeColor/LevelShowBackgroundColor，
            // 这里从测试项里找与总等级同名的项（引擎已把分级颜色写在结果上）。
            TestItemResult? levelItem = string.IsNullOrWhiteSpace(payload.OverallLevel)
                ? null
                : payload.ItemResults.FirstOrDefault(item =>
                    string.Equals(item.Level, payload.OverallLevel, StringComparison.Ordinal));

            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["SerialNumber"] = caseInfo.SerialNumber,
                ["RecordTime"] = caseInfo.RecordTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["Station"] = caseInfo.StationNumber.ToString(CultureInfo.InvariantCulture),
                ["Archive"] = caseInfo.ArchiveName ?? string.Empty,
                ["Level"] = string.IsNullOrWhiteSpace(payload.OverallLevel) ? "-" : payload.OverallLevel!,
                ["Result"] = result,
                ["ResultSummary"] = summary,
                // 老程序 la_outcome：OK 绿底白字 / NG 红底白字（Color.Green=#008000、Color.Red=#FF0000）
                ["ResultForeColor"] = "#FFFFFF",
                ["ResultBackColor"] = payload.OverallOk ? "#008000" : "#FF0000",
                // 老程序 la_level：等级文字/背景颜色来自分级设置，未配置时深灰 + 透明
                ["LevelForeColor"] = levelItem?.LevelTextColor ?? StationPanelTables.ForeColorHex,
                ["LevelBackColor"] = levelItem?.LevelBackgroundColor ?? "Transparent",
                // 老程序 detail 表的「序号」列：无重测时显示「无」
                ["RepeatNumber"] = "无",
            };
        }
    }
}

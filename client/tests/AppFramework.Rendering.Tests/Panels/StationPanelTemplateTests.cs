using System.IO;
using AppFramework.Module.TorqueTest.Case;
using AppFramework.Module.VirtualPosition.Case;
using AppFramework.Rendering.Panels;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Rendering.Tests.Panels;

/// <summary>
/// 老程序整机面板模板（模块内嵌 JSON）的解析与占位符护栏。
///
/// 为什么值得测：
///   · 模板是从老工程 <c>Form1.Designer.cs</c> 机械转录的，尺寸抄错就整张图错位。
///     截图口径是老程序的 <c>control.DrawToBitmap(panel_workstation_N)</c>，所以必须是
///     「单工位面板」631×928，而不是整排工位拼起来的宽度；
///   · 模板是「数据」不是「代码」，错了不会被编译器发现 —— 未知元素类型必须早失败（
///     <see cref="InvalidDataException"/>），否则会安静地画出一张缺控件的面板；
///   · 占位符替换错了会把上一条的序列号印到新图上（现场最忌讳的串号）。
/// </summary>
public sealed class StationPanelTemplateTests
{
    [Fact]
    public void TorqueTemplate_ParsesToLegacyPanelSize()
    {
        StationPanelTemplate template = Parse(TorqueLegacyStationPanelTemplateProvider.Instance);

        Assert.Equal(631, template.Width);
        Assert.Equal(928, template.Height);
        // 老程序导出的 631×928 图像存档整幅是白底（Designer 未声明 BackColor，以现场截图为准）
        Assert.Equal("#FFFFFF", template.BackColorHex);
        Assert.Equal(StationPanelTables.FontFamily, template.FontFamily);
        Assert.True(template.Elements.Count >= 10, $"模板元素过少：{template.Elements.Count}");
    }

    [Fact]
    public void VirtualPositionTemplate_ParsesToLegacyPanelSize()
    {
        StationPanelTemplate template = Parse(VirtualPositionLegacyStationPanelTemplateProvider.Instance);

        Assert.Equal(631, template.Width);
        Assert.Equal(928, template.Height);
        Assert.Equal("#FFFFFF", template.BackColorHex);
        Assert.Equal(StationPanelTables.FontFamily, template.FontFamily);
    }

    [Fact]
    public void Template_ContainsChartPlaceholderAtLegacyGeometry()
    {
        // 图表区必须落在老程序的 (3,135)、624×389（= zedGraphControl1.Size）；位置错了曲线就画到面板外面去
        StationPanelTemplate template = Parse(TorqueLegacyStationPanelTemplateProvider.Instance);
        StationPanelElement chart = Assert.Single(
            template.Elements, element => element.Kind == StationPanelTemplate.ChartKind);

        Assert.Equal(3, chart.X);
        Assert.Equal(135, chart.Y);
        Assert.Equal(624, chart.Width);
        Assert.Equal(389, chart.Height);
    }

    [Fact]
    public void Template_UsesSunnyUiControlsLikeTheOldProgram()
    {
        // 老程序工位页的按钮/输入框/下拉框/标签都是 SunnyUI 控件：换成原生 WinForms 控件
        // 画出来的圆角、填充色、边框色、下拉箭头都不是老程序那个样子。
        StationPanelTemplate template = Parse(TorqueLegacyStationPanelTemplateProvider.Instance);

        Assert.Contains(template.Elements, element => element.Kind == "UILabel" && element.Name == "uiLabel57");
        Assert.Contains(template.Elements, element => element.Kind == "UIComboBox" && element.Name == "cbx_testwork_1");
        Assert.Contains(template.Elements, element => element.Kind == "UITextBox" && element.Name == "tb_setsncode_1");
        Assert.Contains(template.Elements, element => element.Kind == "UIButton" && element.Name == "btn_setsncode_1");
        Assert.Contains(template.Elements, element => element.Kind == "UIButton" && element.Name == "btn_clearsncode_1");

        // 下拉框/输入框的边框色与圆角是 SunnyUI 特有的外观，模板里必须带上
        StationPanelElement combo = template.Elements.Single(element => element.Name == "cbx_testwork_1");
        Assert.Equal("#ADB2B5", combo.RectColorHex);
        Assert.Equal("#FFFFFF", combo.FillColorHex);
        Assert.Equal("None", combo.RadiusSides);
    }

    [Fact]
    public void Template_DeclaresBothSelfDrawnTables()
    {
        // 老程序的两张表不是 DataGridView，是 RedrawingPanelUtils 逐格画的 UILabel 网格：
        // panel_detail（SN + 序号）与 panel_archive（测试项结果），容器几何必须与 Designer 一致。
        StationPanelTemplate template = Parse(TorqueLegacyStationPanelTemplateProvider.Instance);

        StationPanelElement detail = template.Elements.Single(element => element.Table == StationPanelTables.DetailKind);
        Assert.Equal("panel_detail_1", detail.Name);
        Assert.Equal(new[] { 3, 72, 413, 62 }, new[] { detail.X, detail.Y, detail.Width, detail.Height });

        StationPanelElement archive = template.Elements.Single(element => element.Table == StationPanelTables.ArchiveKind);
        Assert.Equal("panel_archive_1", archive.Name);
        Assert.Equal(new[] { 3, 526, 624, 399 }, new[] { archive.X, archive.Y, archive.Width, archive.Height });

        // 列宽合计必须等于容器宽度（老程序出厂配置算出来的，用来校对转录有无多余/缺失的列）
        Assert.Equal(detail.Width, StationPanelTables.Detail.Sum(column => column.Width) - (StationPanelTables.Detail.Count - 1));
        Assert.Equal(
            archive.Width,
            StationPanelTables.Archive.Where(column => column.Visible).Sum(column => column.Width)
                - (StationPanelTables.Archive.Count(column => column.Visible) - 1));
    }

    [Fact]
    public void Template_HasDynamicTextElementsBoundToPlaceholders()
    {
        StationPanelTemplate template = Parse(TorqueLegacyStationPanelTemplateProvider.Instance);

        Assert.Contains(template.Elements, element => element.Text == "{Archive}");
        // 下方的手动输入/扫码框刻意留空：老程序该控件 ShowText=false，截图里不该出现序列号
        // （序列号只出现在 Detail 表的「产品序列号」列里）
        StationPanelElement serialBox = Assert.Single(
            template.Elements, element => element.Name == "tb_setsncode_1");
        Assert.Equal(string.Empty, serialBox.Text);
        // 「N#测试档案」的站号也是运行期才知道的：模板只一份，导 2#/3# 工位不能都写着「1#」
        Assert.Contains(template.Elements, element => element.Name == "uiLabel57" && element.Text == "{Station}#测试档案");
        Assert.Contains(template.Elements, element => element.Text == "{Level}");
        Assert.Contains(template.Elements, element => element.Text == "{Result}");
        // 结果/等级标签的颜色由运行期决定（OK 绿底白字 / NG 红底白字；等级取分级设置）
        Assert.Contains(template.Elements, element => element.ForeColorHex == "{ResultForeColor}");
        Assert.Contains(template.Elements, element => element.BackColorHex == "{ResultBackColor}");
        // 右上角工位码位置：老程序 RefreshQRCode 给选中工位贴 image_select_success（绿色√），
        // 模板贴同一张内嵌原图；且不搬运源图局部（避免把上一条的码印到新图上）
        StationPanelElement qrCode = Assert.Single(
            template.Elements, element => element.Kind == "PictureBox");
        Assert.Equal("pbx_qrcode_show_1", qrCode.Name);
        Assert.Equal(new[] { 562, 2, 65, 65 }, new[] { qrCode.X, qrCode.Y, qrCode.Width, qrCode.Height });
        Assert.Equal("image_select_success.png", qrCode.ImageResource);
        Assert.DoesNotContain(template.Elements, element => element.IsSourceBackdrop);
    }

    [Fact]
    public void Parse_UnknownKind_Throws()
    {
        const string json = """
            {
              "Width": 100,
              "Height": 100,
              "BackColorHex": "#FFFFFF",
              "Elements": [ { "Kind": "RadioButton", "Name": "r1", "X": 0, "Y": 0, "Width": 10, "Height": 10 } ]
            }
            """;

        Assert.Throws<InvalidDataException>(() => StationPanelTemplateParser.Parse(json));
    }

    [Fact]
    public void Parse_InvalidSize_Throws()
    {
        const string json = """{ "Width": 0, "Height": 928, "BackColorHex": "#FFFFFF", "Elements": [] }""";

        Assert.Throws<InvalidDataException>(() => StationPanelTemplateParser.Parse(json));
    }

    [Fact]
    public void Parse_EmptyOrBrokenJson_Throws()
    {
        Assert.Throws<InvalidDataException>(() => StationPanelTemplateParser.Parse("  "));
        Assert.Throws<InvalidDataException>(() => StationPanelTemplateParser.Parse("{ not json"));
    }

    [Fact]
    public void Substitute_KnownPlaceholdersReplaced_UnknownKeptVerbatim()
    {
        List<string> warnings = [];
        Dictionary<string, string> values = new(StringComparer.Ordinal) { ["SerialNumber"] = "SN20260506" };

        string text = StationPanelText.Substitute("SN={SerialNumber} / X={Unknown}", values, warnings);

        // 未知占位符原样保留：产出图上能一眼看出模板笔误
        Assert.Equal("SN=SN20260506 / X={Unknown}", text);
        Assert.Single(warnings);
    }

    [Fact]
    public void Substitute_WithoutPlaceholder_ReturnsTemplateUnchanged()
    {
        Assert.Equal("清空(Clear)", StationPanelText.Substitute("清空(Clear)", Values(), warnings: null));
        Assert.Equal(string.Empty, StationPanelText.Substitute(null, Values(), warnings: null));
    }

    [Fact]
    public void BuildValues_UsesImportedTestInfo()
    {
        CaseRecord record = new(
            @"C:\cases\SN1", "SN1", new DateTime(2026, 5, 6, 7, 8, 9), 2, "档案A", HasTestInfoFromFile: true);
        PersistencePayload payload = new() { OverallOk = true, OverallLevel = "A" };

        Dictionary<string, string> values = StationPanelText.BuildValues(record, payload);

        Assert.Equal("SN1", values["SerialNumber"]);
        Assert.Equal("2026-05-06 07:08:09", values["RecordTime"]);
        Assert.Equal("2", values["Station"]);
        Assert.Equal("档案A", values["Archive"]);
        Assert.Equal("A", values["Level"]);
        // 等级优先作为 ResultSummary（老程序 la_level / la_outcome 两个标签的来源）
        Assert.Equal("A", values["ResultSummary"]);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static StationPanelTemplate Parse(ILegacyStationPanelTemplateProvider provider)
        => StationPanelTemplateParser.Parse(provider.GetLegacyStationPanelTemplateJson());

    private static Dictionary<string, string> Values() => new(StringComparer.Ordinal) { ["SerialNumber"] = "SN1" };
}

using AppFramework.Data.Processing.Legacy;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 老程序导出档案解析器 <see cref="LegacyArchiveImporter"/> 的入口契约与「脏数据不抛异常」护栏。
///
/// 为什么值得测：导入是老档案进入新数据链的唯一通道，且输入完全不可控——老程序用 Newtonsoft 把
/// <c>System.Drawing.Color</c> 写成 <c>{A,R,G,B,Name,...}</c> 对象，手改档案又可能出现
/// <c>#AARRGGBB</c>/<c>#RRGGBB</c>/颜色名；导出文件的顶层既可能是数组、也可能是单个对象或包一层
/// 的 <c>{ "Archives": [...] }</c>。这些分支一旦漏掉，表现为「导入后等级颜色全丢」或「整份档案打不开」，
/// 现场极难归因。此处只测解析层，不涉及表格映射与建图（见 TableBuilder/Converter 测试）。
/// </summary>
public sealed class LegacyArchiveImporterTests
{
    [Fact]
    public void Parse_ColorForms_NormalizeToSameArgb()
    {
        // 老程序 Newtonsoft 会写 {A,R,G,B,Name,...} 对象；手改档案可能是 8/6 位十六进制或颜色名；
        // A=0 的 Color.Transparent 与字段缺失（null）必须能区分（前者是「明确透明」，后者是「未设置」）
        const string json = """
        [
          {
            "ArchiveName": "颜色档案",
            "TestParams": [
              {
                "Id": "8f1c3a2e-0000-0000-0000-000000000001",
                "TestName": "颜色行",
                "TestType": 1,
                "Enable": true,
                "LevelSettings": [
                  { "LevelName": "对象", "LevelSortNumber": 0, "LevelJudgeRange": "[0,1]", "LevelShowForeColor": { "A": 255, "R": 17, "G": 34, "B": 51, "Name": "" }, "LevelShowBackgroundColor": { "A": 255, "R": 0, "G": 128, "B": 255, "Name": "", "IsKnownColor": false, "IsEmpty": false } },
                  { "LevelName": "八位", "LevelSortNumber": 1, "LevelJudgeRange": "[1,2]", "LevelShowBackgroundColor": "#FF0080FF" },
                  { "LevelName": "六位", "LevelSortNumber": 2, "LevelJudgeRange": "[2,3]", "LevelShowBackgroundColor": "#0080FF" },
                  { "LevelName": "颜色名", "LevelSortNumber": 3, "LevelJudgeRange": "[3,4]", "LevelShowBackgroundColor": "blue" },
                  { "LevelName": "透明", "LevelSortNumber": 4, "LevelJudgeRange": "[4,5]", "LevelShowBackgroundColor": { "A": 0, "R": 0, "G": 0, "B": 0, "Name": "Transparent" } },
                  { "LevelName": "空", "LevelSortNumber": 5, "LevelJudgeRange": "[5,6]", "LevelShowBackgroundColor": null }
                ]
              }
            ]
          }
        ]
        """;

        LegacyImportResult result = LegacyArchiveImporter.Parse(json);

        Assert.Empty(result.Diagnostics);
        LegacyArchiveDocument document = Assert.Single(result.Archives);
        List<LegacyLevelSetting> settings = document.Raw.TestParams[0].LevelSettings;

        Assert.Equal(6, settings.Count);
        Assert.Equal("#FF112233", settings[0].LevelShowForeColor);
        Assert.Equal("#FF0080FF", settings[0].LevelShowBackgroundColor);
        Assert.Equal("#FF0080FF", settings[1].LevelShowBackgroundColor);
        Assert.Equal("#FF0080FF", settings[2].LevelShowBackgroundColor);
        Assert.Equal("#FF0000FF", settings[3].LevelShowBackgroundColor);
        Assert.Equal("#00000000", settings[4].LevelShowBackgroundColor);
        Assert.Equal(string.Empty, settings[5].LevelShowBackgroundColor);
    }

    [Fact]
    public void Parse_AcceptsArraySingleObjectAndWrapper()
    {
        // 老程序的导出文件在三种形态间出现过：顶层数组（多档案）、单个对象、包一层 { "Archives": [...] }
        const string single = """{ "ArchiveName": "A1" }""";

        Assert.Single(LegacyArchiveImporter.Parse(single).Archives);
        Assert.Equal(2, LegacyArchiveImporter.Parse($"[{single},{single}]").Archives.Count);
        Assert.Equal(2, LegacyArchiveImporter.Parse($"{{ \"Archives\": [{single},{single}] }}").Archives.Count);
    }

    [Fact]
    public void Parse_UnnamedArchive_FallsBackToIndexAndCountsRows()
    {
        // 下拉框要有可读文本：无名档案按序号兜底；两个计数字段是导入前概览
        const string json = """
        {
          "TestParams": [
            { "Id": "8f1c3a2e-0000-0000-0000-000000000001", "TestType": 1, "Enable": true },
            { "Id": "8f1c3a2e-0000-0000-0000-000000000002", "TestType": 3, "Enable": true }
          ],
          "CalculateTestParams": [
            { "Id": "8f1c3a2e-0000-0000-0000-000000000003", "CalculateType": 0 }
          ]
        }
        """;

        LegacyArchiveDocument document = Assert.Single(LegacyArchiveImporter.Parse(json).Archives);

        Assert.Equal("#1", document.Name);
        Assert.Equal(0, document.Index);
        Assert.Equal(2, document.TestItemCount);
        Assert.Equal(1, document.CalculationCount);
    }

    [Fact]
    public void Parse_MapsArchiveLevelFilterToFilterSettings()
    {
        // 档案级滤波是本次改造的核心：老程序的滤波参数必须原样落到 FilterSettings，
        // 后续由转换器为每个被使用的数据源各生成一个滤波节点
        const string json = """
        {
          "ArchiveName": "滤波档案",
          "SmoothFilterType": 3,
          "SmoothFilterTimes": 4,
          "SmoothWindowSize": 7,
          "SmoothFilterAlpha": 0.35,
          "SmoothFilterCutoffFrequency": 12.5
        }
        """;

        LegacyArchiveDocument document = Assert.Single(LegacyArchiveImporter.Parse(json).Archives);
        LegacyFilterSettings filter = document.Filter;

        Assert.True(filter.IsEnabled);
        Assert.False(filter.IsUnsupported);
        Assert.Equal("Filter.Butterworth", filter.ToolId);
        Assert.Equal(3, filter.Type);
        Assert.Equal(4, filter.Times);
        Assert.Equal(7, filter.WindowSize);
        Assert.Equal(0.35, filter.Alpha);
        Assert.Equal(12.5, filter.CutoffFrequency);
    }

    [Fact]
    public void Parse_UnknownFields_DoNotFailAndKeepKnownValues()
    {
        // 不同工程副本的档案字段会有增删：未知字段由 JsonExtensionData 兜底接收，已知字段照常取值
        const string json = """
        {
          "ArchiveName": "未知字段",
          "FutureFlag": 42,
          "TestParams": [
            {
              "Id": "8f1c3a2e-0000-0000-0000-000000000001",
              "TestName": "行一",
              "TestType": 1,
              "Enable": true,
              "UnknownNested": { "a": [1, 2, 3], "b": null }
            }
          ],
          "CalculateTestParams": [
            {
              "Id": "8f1c3a2e-0000-0000-0000-000000000002",
              "TestName": "算一",
              "CalculateType": 0,
              "CalculateExpression": [ { "ExpressionType": 0, "Symbol": "1", "Unknown": true } ]
            }
          ]
        }
        """;

        LegacyImportResult result = LegacyArchiveImporter.Parse(json);

        Assert.Empty(result.Diagnostics);
        LegacyArchiveDocument document = Assert.Single(result.Archives);
        Assert.Equal("未知字段", document.Name);
        Assert.Equal("行一", document.Raw.TestParams[0].TestName);
        Assert.Equal("算一", document.Raw.CalculateTestParams[0].TestName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ 这不是 json")]
    [InlineData("[]")]
    [InlineData("123")]
    public void Parse_InvalidInput_ReturnsImportFailedDiagnosticInsteadOfThrowing(string? json)
    {
        // 窗口只显示诊断、不能崩：空串/坏 JSON/没有档案都转成 ImportFailed 错误
        LegacyImportResult result = LegacyArchiveImporter.Parse(json);

        Assert.Empty(result.Archives);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ImportFailed && d.Severity == GraphTableSeverity.Error);
    }

    [Fact]
    public void LoadFromFile_MissingFile_ReturnsImportFailedDiagnostic()
    {
        string path = Path.Combine(Path.GetTempPath(), $"afw-legacy-missing-{Guid.NewGuid():N}.json");

        LegacyImportResult result = LegacyArchiveImporter.LoadFromFile(path);

        Assert.Empty(result.Archives);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ImportFailed);
    }
}

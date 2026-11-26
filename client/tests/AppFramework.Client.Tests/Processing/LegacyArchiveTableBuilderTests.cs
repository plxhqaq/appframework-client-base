using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 老档案 → 表格的字段搬运与「不可转换类型直接舍弃」护栏（<see cref="LegacyArchiveTableBuilder"/>）。
///
/// 为什么值得测：表格是用户批量核对/微调的唯一界面，建表阶段一旦把类型码搞错（Go/Back 曲线、
/// 统计语义），生成的整条数据链都会判错且现场只能靠逐条比对老程序发现；而 0/13/18/19 这类
/// 虚位工程遗留类型必须「丢行 + 出诊断」而不是「留行 + 生成失败」，否则用户看到的是无法解释的错误。
/// 这里逐码钉住默认表（扭力现场口径）的 28 个可转换类型曲线归属、6 个不可转换码的舍弃，
/// 以及三个开关与分级的映射；另钉住「同码换表语义不同」——这是模块各自声明映射的前提。
/// </summary>
public sealed class LegacyArchiveTableBuilderTests
{
    [Theory]
    [InlineData(1, LegacyCurve.Go, LegacyTestKind.MaxY)]
    [InlineData(2, LegacyCurve.Go, LegacyTestKind.MinY)]
    [InlineData(3, LegacyCurve.Back, LegacyTestKind.MaxY)]
    [InlineData(4, LegacyCurve.Back, LegacyTestKind.MinY)]
    [InlineData(5, LegacyCurve.Go, LegacyTestKind.AverageY)]
    [InlineData(6, LegacyCurve.Back, LegacyTestKind.AverageY)]
    [InlineData(7, LegacyCurve.Go, LegacyTestKind.MaxX)]
    [InlineData(8, LegacyCurve.Go, LegacyTestKind.MinX)]
    [InlineData(9, LegacyCurve.Back, LegacyTestKind.MaxX)]
    [InlineData(10, LegacyCurve.Back, LegacyTestKind.MinX)]
    [InlineData(11, LegacyCurve.Go, LegacyTestKind.AverageX)]
    [InlineData(12, LegacyCurve.Back, LegacyTestKind.AverageX)]
    [InlineData(14, LegacyCurve.Go, LegacyTestKind.XByY)]
    [InlineData(15, LegacyCurve.Back, LegacyTestKind.XByY)]
    [InlineData(16, LegacyCurve.Go, LegacyTestKind.YByX)]
    [InlineData(17, LegacyCurve.Back, LegacyTestKind.YByX)]
    [InlineData(20, LegacyCurve.Go, LegacyTestKind.InflectionConcave)]
    [InlineData(21, LegacyCurve.Go, LegacyTestKind.InflectionConvex)]
    [InlineData(22, LegacyCurve.Go, LegacyTestKind.DescendingInflectionConcave)]
    [InlineData(23, LegacyCurve.Go, LegacyTestKind.DescendingInflectionConvex)]
    [InlineData(24, LegacyCurve.Back, LegacyTestKind.InflectionConcave)]
    [InlineData(25, LegacyCurve.Back, LegacyTestKind.InflectionConvex)]
    [InlineData(26, LegacyCurve.Back, LegacyTestKind.ExtremaValley)]
    [InlineData(27, LegacyCurve.Back, LegacyTestKind.ExtremaPeak)]
    [InlineData(28, LegacyCurve.Back, LegacyTestKind.DescendingInflectionConcave)]
    [InlineData(29, LegacyCurve.Back, LegacyTestKind.DescendingInflectionConvex)]
    [InlineData(30, LegacyCurve.Go, LegacyTestKind.ExtremaValley)]
    [InlineData(31, LegacyCurve.Go, LegacyTestKind.ExtremaPeak)]
    public void Build_SupportedTestTypes_CreateRowWithDerivedCurve(int code, LegacyCurve curve, LegacyTestKind kind)
    {
        // 枚举名自带曲线语义（Go/Back），表格「曲线」列是只读派生，不允许与类型码不一致
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(
            Document(TestParam(code, $"行{code}")));

        GraphTableTestItemRow row = Assert.Single(table.TestItems);
        Assert.Equal(code, row.TestTypeCode);
        Assert.Equal(curve, row.Curve);
        Assert.NotNull(row.TestTypeInfo);
        Assert.Equal(kind, row.TestTypeInfo!.Kind);
        Assert.DoesNotContain(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.UnsupportedTestType);
    }

    [Theory]
    [InlineData(20, LegacyCurve.Go, LegacyTestKind.MaxY)]      // 虚位 20 = 去程 Y 最大值（扭力 20 是凹拐点）
    [InlineData(24, LegacyCurve.Go, LegacyTestKind.AverageY)]  // 虚位 24 = 去程 Y 平均值（扭力 24 是回程凹拐点）
    [InlineData(31, LegacyCurve.Back, LegacyTestKind.AverageX)]
    [InlineData(35, LegacyCurve.Back, LegacyTestKind.YByX)]
    public void Build_VirtualPositionMapping_DecodesCodeByThatTable(int code, LegacyCurve curve, LegacyTestKind kind)
    {
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(
            Document(TestParam(code, $"虚位行{code}")), LegacyTypeCatalog.VirtualPosition);

        GraphTableTestItemRow row = Assert.Single(table.TestItems);
        Assert.Equal(code, row.TestTypeCode);
        Assert.Equal(curve, row.Curve);
        Assert.Equal(kind, row.TestTypeInfo!.Kind);
    }

    [Fact]
    public void Build_VirtualPositionMapping_DropsReferencePointOnlyTypes()
    {
        // 虚位 36-38 只是把前置算好的参考点输出/判定（GetSpecialPoint*），本身不做曲线计算，
        // 无法映射成独立节点 → 舍弃并出诊断，而不是生成一条算不出结果的链
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(
            Document(TestParam(36, "拐点"), TestParam(37, "拐点X"), TestParam(38, "拐点Y")),
            LegacyTypeCatalog.VirtualPosition);

        Assert.Empty(table.TestItems);
        Assert.Equal(3, table.Diagnostics.Count(d => d.Code == GraphTableDiagnosticCode.UnsupportedTestType));
    }

    [Fact]
    public void Build_SameCodeAcrossMappings_YieldsDifferentSemantics()
    {
        // 模块各自声明映射表的意义就在这里：同一个 24 号，扭力读成回程凹拐点、虚位读成去程 Y 平均值。
        // 任何“把两套合并成一张全局表”的回退都会在这里红。
        GraphTableDocument torque = LegacyArchiveTableBuilder.Build(
            Document(TestParam(24, "行")), LegacyTypeCatalog.TorqueTest);
        GraphTableDocument virtualPosition = LegacyArchiveTableBuilder.Build(
            Document(TestParam(24, "行")), LegacyTypeCatalog.VirtualPosition);

        Assert.Equal(LegacyCurve.Back, Assert.Single(torque.TestItems).Curve);
        Assert.Equal(LegacyTestKind.InflectionConcave, Assert.Single(torque.TestItems).TestTypeInfo!.Kind);
        Assert.Equal(LegacyCurve.Go, Assert.Single(virtualPosition.TestItems).Curve);
        Assert.Equal(LegacyTestKind.AverageY, Assert.Single(virtualPosition.TestItems).TestTypeInfo!.Kind);
    }

    [Theory]
    [InlineData(0)]   // None
    [InlineData(13)]  // 老枚举中不存在
    [InlineData(18)]  // SpaceXZero（新工具无等价物）
    [InlineData(19)]  // SpaceXTestStart
    [InlineData(32)]  // 虚位 32-38 不属于扭力表
    [InlineData(99)]
    public void Build_UnsupportedTestTypes_AreDroppedWithError(int code)
    {
        // 虚位工程遗留类型：不建行（避免用户在表格里看到无法生成的类型）但必须留错误诊断
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(
            Document(TestParam(code, "遗留行")));

        Assert.Empty(table.TestItems);
        GraphTableDiagnostic diagnostic = Assert.Single(
            table.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.UnsupportedTestType);
        Assert.Equal(GraphTableSeverity.Error, diagnostic.Severity);
        Assert.Equal(code.ToString(), diagnostic.Args[0]);
        Assert.Equal("遗留行", diagnostic.Args[1]);
    }

    [Fact]
    public void Build_MapsIgnoreHiddenEnableFlags()
    {
        // 老程序三个开关语义：IsIgnore = 不显示判定（取反进 JudgeEnabled）、IsHidden = 结果列表隐藏、Enable = 启用
        LegacyTestParam ignored = TestParam(1, "忽略判定", configure: p =>
        {
            p.IsIgnore = true;
            p.IsHidden = true;
            p.Enable = false;
        });
        LegacyTestParam normal = TestParam(3, "正常行", configure: p => p.Enable = true);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(Document(ignored, normal));

        Assert.Equal(2, table.TestItems.Count);
        Assert.False(table.TestItems[0].JudgeEnabled);
        Assert.True(table.TestItems[0].IsHidden);
        Assert.False(table.TestItems[0].IsEnabled);
        Assert.True(table.TestItems[1].JudgeEnabled);
        Assert.False(table.TestItems[1].IsHidden);
        Assert.True(table.TestItems[1].IsEnabled);
    }

    [Fact]
    public void Build_MapsLevelsToRgbAndKeepsSummaryOrder()
    {
        // 分级颜色在老档案里是 #AARRGGBB；节点里存 #RRGGBB，背景 A=0 视为「未设置」。
        // 表格只显示摘要，顺序必须按 LevelSortNumber（老程序按它逐级匹配）
        LegacyTestParam param = TestParam(1, "分级行", configure: p =>
        {
            p.LevelSettings =
            [
                new LegacyLevelSetting
                {
                    LevelName = "B级",
                    LevelSortNumber = 1,
                    LevelJudgeRange = "[1,2]",
                    LevelShowForeColor = "#FF112233",
                    LevelShowBackgroundColor = "#80FFFFFF"
                },
                new LegacyLevelSetting
                {
                    LevelName = "A级",
                    LevelSortNumber = 0,
                    LevelJudgeRange = "[0,1]",
                    LevelShowForeColor = "#FF000000",
                    LevelShowBackgroundColor = "#00000000"
                }
            ];
        });

        GraphTableTestItemRow row = Assert.Single(LegacyArchiveTableBuilder.Build(Document(param)).TestItems);

        Assert.Equal(2, row.Levels.Count);
        Assert.Equal("A级", row.Levels[0].LevelName);
        Assert.Equal("#112233", row.Levels[1].Color);
        Assert.Equal("#FFFFFF", row.Levels[1].BackgroundColor);
        Assert.Equal(string.Empty, row.Levels[0].BackgroundColor);
        Assert.Equal("A级:[0,1]; B级:[1,2]", row.LevelSummary);
    }

    [Fact]
    public void Build_FillsSortNumbersForRowsWithoutExplicitValue()
    {
        // 老档案有 -1（未赋值）与重复序号：表格补齐成 1..N（显式序号优先保留），
        // 生成时这一列直接当输出排序号用
        LegacyTestParam unset = TestParam(1, "未赋值", configure: p => p.SortNumber = -1);
        LegacyTestParam explicitTwo = TestParam(3, "显式二", configure: p => p.SortNumber = 2);
        LegacyTestParam unsetAgain = TestParam(5, "未赋值二", configure: p => p.SortNumber = -1);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(Document(unset, explicitTwo, unsetAgain));

        Assert.Equal(new[] { 1, 2, 3 }, table.TestItems.Select(r => r.SortNumber));
    }

    [Fact]
    public void Build_SortNumbersStayUniqueAcrossTestItemsAndCalculations()
    {
        // 老程序测试项与计算项是两张表、各自从 0 起独立编号；生成后两者都落成输出项、共用一套排序号，
        // 按表分别补号就会撞号（输出列表出现 1、1，2、2 的重复序号），所以必须整表统一编排
        LegacyTestParam first = TestParam(1, "测试一", configure: p => p.SortNumber = 0);
        LegacyTestParam second = TestParam(3, "测试二", configure: p => p.SortNumber = 1);
        LegacyCalculateParam calcFirst = Calculate(0, "计算一", configure: c => c.SortNumber = 0);
        LegacyCalculateParam calcSecond = Calculate(0, "计算二", configure: c => c.SortNumber = 1);

        LegacyArchive raw = new() { ArchiveName = "测试档案" };
        raw.TestParams.AddRange([first, second]);
        raw.CalculateTestParams.AddRange([calcFirst, calcSecond]);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(
            new LegacyArchiveDocument { Raw = raw, Index = 0 });

        // 测试项在前、计算项在后，且各自保持老档案的表内先后（0 基序号不能因「未赋值」被挪到末尾）
        int[] numbers =
        [
            .. table.TestItems.Select(r => r.SortNumber),
            .. table.Calculations.Select(r => r.SortNumber)
        ];
        Assert.Equal(new[] { 1, 2, 3, 4 }, numbers);
    }

    [Fact]
    public void Build_NonCustomFormulaCalculation_IsKeptAsEnhancedRow()
    {
        // 需求变更：非 CustomFormula 的区间/查找类型不再舍弃，按目录建行（CalculateTypeCode=5 → Interval/Y Average）。
        // 无变量也允许保留（参考点留给编辑器补），不再出 UnsupportedCalculateType / ExpressionEmpty。
        LegacyCalculateParam calc = Calculate(5, "区间增强");

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, TestParam(1, "行一")));

        GraphTableCalculationRow row = Assert.Single(table.Calculations);
        Assert.Equal(5, row.CalculateTypeCode);
        Assert.Equal(LegacyCalculationKind.Interval, row.CalculationInfo!.Kind);
        Assert.DoesNotContain(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.UnsupportedCalculateType);
        Assert.DoesNotContain(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ExpressionEmpty);
    }

    [Fact]
    public void Build_EnhancedCalculationReferencingUnknownRow_EmitsCalculationChainUnsupported()
    {
        // 增强类型的变量若指向计算项/已舍弃行（不在 testById）：出 CalculationChainUnsupported（而非 CustomFormula 的 CalculationReferenceUnsupported），整行舍弃
        LegacyCalculateParam calc = Calculate(1, "区间引用", configure: c => c.CalculateExpression =
        [
            new LegacySingleExpression
            {
                ExpressionType = 1,
                Variable = new LegacyVariable { TestParamId = Guid.NewGuid(), ValueAxis = 2 }
            }
        ]);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, TestParam(1, "行一")));

        Assert.Empty(table.Calculations);
        GraphTableDiagnostic diagnostic = Assert.Single(
            table.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.CalculationChainUnsupported);
        Assert.Equal("区间引用", diagnostic.Args[0]);
    }

    [Fact]
    public void Build_EmptyExpression_IsDroppedWithError()
    {
        LegacyCalculateParam calc = Calculate(0, "空表达式", configure: c => c.CalculateExpression = null);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, TestParam(1, "行一")));

        Assert.Empty(table.Calculations);
        Assert.Contains(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ExpressionEmpty && d.Args[0] == "空表达式");
    }

    [Fact]
    public void Build_CalculationReferencingUnknownRow_IsDroppedWithError()
    {
        // 引用计算项、已舍弃的遗留类型或空引用：v1 不支持计算项链，整行舍弃并说明原因
        LegacyCalculateParam calc = Calculate(0, "链式", configure: c => c.CalculateExpression =
        [
            new LegacySingleExpression
            {
                ExpressionType = 1,
                Variable = new LegacyVariable { TestParamId = Guid.NewGuid(), ValueAxis = 2 }
            }
        ]);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, TestParam(1, "行一")));

        Assert.Empty(table.Calculations);
        GraphTableDiagnostic diagnostic = Assert.Single(
            table.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.CalculationReferenceUnsupported);
        Assert.Equal("链式", diagnostic.Args[0]);
    }

    [Fact]
    public void Build_CalculationWithKnownVariables_BuildsPreviewAndTokens()
    {
        // 预览文本里的变量名是老程序的 A/B/C 口径（带被引用行名便于核对），Tokens 保留取值轴供生成期烘焙补偿
        LegacyTestParam first = TestParam(1, "测试一");
        LegacyTestParam second = TestParam(7, "测试二");
        LegacyCalculateParam calc = Calculate(0, "计算一", configure: c =>
        {
            c.SortNumber = -1;
            c.CalculateExpression =
            [
                new LegacySingleExpression
                {
                    ExpressionType = 1,
                    Variable = new LegacyVariable { TestParamId = first.Id, ValueAxis = 2 }
                },
                new LegacySingleExpression { ExpressionType = 0, Symbol = "+" },
                new LegacySingleExpression
                {
                    ExpressionType = 1,
                    Variable = new LegacyVariable { TestParamId = second.Id, ValueAxis = 1 }
                },
                new LegacySingleExpression { ExpressionType = 2, Symbol = "*2" }
            ];
        });

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, first, second));

        GraphTableCalculationRow row = Assert.Single(table.Calculations);
        // 预览按 (点,轴) 命名并附 X/Y 后缀：first 引用 Axis=2(Y)、second 引用 Axis=1(X)
        Assert.Equal("A(测试一 Y)+B(测试二 X)*2", row.ExpressionPreview);
        Assert.Equal(4, row.Tokens.Count);
        Assert.True(row.Tokens[0].IsVariable);
        Assert.Equal(first.Id, row.Tokens[0].TestId);
        Assert.Equal(2, row.Tokens[0].Axis);
        Assert.Equal("+", row.Tokens[1].Text);
        Assert.Equal(1, row.Tokens[2].Axis);
        Assert.Equal("*2", row.Tokens[3].Text);
        // 计算项未赋值序号：接在两条测试项（1、2）之后取 3 —— 两者都是输出项、共用同一套排序号
        Assert.Equal(3, row.SortNumber);
    }

    [Fact]
    public void Build_SameTestBothAxes_PreviewDistinguishesVariablePerAxis()
    {
        // 需求③：同一测试项的 X 与 Y 引用是两个不同变量 —— 不能因 TestId 相同被并成一个 A；
        // 预览按 (点,轴) 命名并各附 X/Y 后缀，GetVariableReferences 同口径拆成两条
        LegacyTestParam source = TestParam(1, "力值");
        LegacyCalculateParam calc = Calculate(0, "计算一", configure: c => c.CalculateExpression =
        [
            new LegacySingleExpression { ExpressionType = 1, Variable = new LegacyVariable { TestParamId = source.Id, ValueAxis = 2 } },
            new LegacySingleExpression { ExpressionType = 0, Symbol = "+" },
            new LegacySingleExpression { ExpressionType = 1, Variable = new LegacyVariable { TestParamId = source.Id, ValueAxis = 1 } }
        ]);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, source));

        GraphTableCalculationRow row = Assert.Single(table.Calculations);
        Assert.Equal("A(力值 Y)+B(力值 X)", row.ExpressionPreview);
        IReadOnlyList<CalculationVariableReference> references = row.GetVariableReferences();
        Assert.Equal(2, references.Count);
        Assert.Equal(2, references[0].Axis);
        Assert.Equal("A", references[0].VariableName);
        Assert.Equal(1, references[1].Axis);
        Assert.Equal("B", references[1].VariableName);
    }

    [Fact]
    public void ApplyEditedExpression_CustomVariableName_RoundTripsAcrossReopen()
    {
        // 需求②：编辑器回写的 token 带自定义变量名，重开后 GetExpressionText/GetVariableReferences
        // 须复现该名（而非回落位置名 A/B）；同一点用不同名区分 X/Y 并存
        LegacyTestParam source = TestParam(1, "力值");
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(Calculate(0, "计算一"), source));
        GraphTableCalculationRow row = Assert.Single(table.Calculations);

        Dictionary<string, (Guid TestId, int Axis)> nameMap = new()
        {
            ["fx"] = (source.Id, 1),
            ["fy"] = (source.Id, 2)
        };
        row.ApplyEditedExpression("fy+fx*2", nameMap, _ => "力值");

        Assert.Equal("fy+fx*2", row.GetExpressionText());
        IReadOnlyList<CalculationVariableReference> references = row.GetVariableReferences();
        Assert.Equal(2, references.Count);
        Assert.Equal("fy", references[0].VariableName);
        Assert.Equal(2, references[0].Axis);
        Assert.Equal("fx", references[1].VariableName);
        Assert.Equal(1, references[1].Axis);
        // 编辑回写的预览与导入口径一致：自定义名 + (点,轴) X/Y 后缀
        Assert.Equal("fy(力值 Y)+fx(力值 X)*2", row.ExpressionPreview);
    }

    [Fact]
    public void GetVariableReferences_ImportTokensWithoutName_FallBackToPositionalNaming()
    {
        // 护栏：导入 token（VariableName=null）不受自定义名分支影响，仍按首现顺序回落 A/B/C 位置名
        LegacyTestParam first = TestParam(1, "测试一");
        LegacyTestParam second = TestParam(7, "测试二");
        LegacyCalculateParam calc = Calculate(0, "计算一", configure: c => c.CalculateExpression =
        [
            new LegacySingleExpression { ExpressionType = 1, Variable = new LegacyVariable { TestParamId = first.Id, ValueAxis = 2 } },
            new LegacySingleExpression { ExpressionType = 0, Symbol = "+" },
            new LegacySingleExpression { ExpressionType = 1, Variable = new LegacyVariable { TestParamId = second.Id, ValueAxis = 2 } }
        ]);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(WithCalculation(calc, first, second));
        GraphTableCalculationRow row = Assert.Single(table.Calculations);

        IReadOnlyList<CalculationVariableReference> references = row.GetVariableReferences();
        Assert.Equal(2, references.Count);
        Assert.Equal("A", references[0].VariableName);
        Assert.Equal("B", references[1].VariableName);
        // 无名 token 的表达式文本同样回落位置名
        Assert.Equal("A+B", row.GetExpressionText());
    }

    [Fact]
    public void Build_CarriesArchiveNameOverallLevelSourceAndFilter()
    {
        // 档案级信息必须原样带到表格：档案名（下拉显示）、总等级来源（生成时解析成输出节点）、滤波参数（生成滤波节点）
        Guid gradeBasis = Guid.NewGuid();
        LegacyArchive raw = new()
        {
            ArchiveName = "档案A",
            TestGradeBasis = gradeBasis
        };
        raw.TestParams.Add(TestParam(1, "行一"));
        LegacyArchiveDocument document = new()
        {
            Raw = raw,
            Index = 2,
            Filter = new LegacyFilterSettings { Type = 1, Times = 3, WindowSize = 5 }
        };

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(document);

        Assert.Equal("档案A", table.ArchiveName);
        Assert.Equal(gradeBasis, table.OverallLevelSourceTestId);
        Assert.Equal(1, table.Filter.Type);
        Assert.Equal(3, table.Filter.Times);
        Assert.Equal(5, table.Filter.WindowSize);
    }

    [Fact]
    public void Build_NoConvertibleRows_EmitsNothingToGenerateError()
    {
        GraphTableDocument table = LegacyArchiveTableBuilder.Build(Document());

        Assert.Empty(table.TestItems);
        Assert.Empty(table.Calculations);
        Assert.Contains(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.NothingToGenerate && d.Severity == GraphTableSeverity.Error);
    }

    [Fact]
    public void Build_AllRowsDisabled_EmitsNoEnabledRowWarning()
    {
        LegacyTestParam disabled = TestParam(1, "禁用行", configure: p => p.Enable = false);

        GraphTableDocument table = LegacyArchiveTableBuilder.Build(Document(disabled));

        Assert.Contains(table.Diagnostics, d => d.Code == GraphTableDiagnosticCode.NoEnabledRow && d.Severity == GraphTableSeverity.Warning);
    }

    private static LegacyArchiveDocument Document(params LegacyTestParam[] testParams)
        => Document(testParams, calc: null);

    private static LegacyArchiveDocument WithCalculation(LegacyCalculateParam calc, params LegacyTestParam[] testParams)
        => Document(testParams, calc);

    private static LegacyArchiveDocument Document(LegacyTestParam[] testParams, LegacyCalculateParam? calc)
    {
        LegacyArchive raw = new() { ArchiveName = "测试档案" };
        raw.TestParams.AddRange(testParams);
        if (calc is not null)
        {
            raw.CalculateTestParams.Add(calc);
        }

        return new LegacyArchiveDocument { Raw = raw, Index = 0 };
    }

    private static LegacyTestParam TestParam(int code, string name, Action<LegacyTestParam>? configure = null)
    {
        LegacyTestParam param = new()
        {
            Id = Guid.NewGuid(),
            SortNumber = -1,
            TestName = name,
            TestType = code,
            Enable = true
        };
        configure?.Invoke(param);
        return param;
    }

    private static LegacyCalculateParam Calculate(int type, string name, Action<LegacyCalculateParam>? configure = null)
    {
        LegacyCalculateParam calc = new()
        {
            Id = Guid.NewGuid(),
            SortNumber = -1,
            TestName = name,
            CalculateType = type,
            CalculateExpression = [new LegacySingleExpression { ExpressionType = 0, Symbol = "1" }]
        };
        configure?.Invoke(calc);
        return calc;
    }
}

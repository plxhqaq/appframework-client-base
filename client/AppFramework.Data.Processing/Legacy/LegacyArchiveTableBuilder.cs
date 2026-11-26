using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 老档案 → 表格：只做「能不能转」的判定与字段搬运，不生成图。
    /// 不可转换的类型（遗留测试类型 0/13/18/19/&gt;31、目录未登记的计算类型）在此舍弃并出诊断，
    /// 保证表格里剩下的每一行都是可生成的。计算项除 CustomFormula 外的区间/查找类型同样建行，
    /// 参考点与增强语义留待转换阶段按目录派生。
    /// </summary>
    public static class LegacyArchiveTableBuilder
    {

        /// <summary>把一个已解析档案转成表格文档。</summary>
        /// <param name="document">已解析档案</param>
        /// <param name="mapping">
        /// 档案所属测试模块声明的测试类型映射表（<c>ITestModuleDescriptor.LegacyImportMapping</c>）；
        /// null = 框架默认表（扭力现场口径）。老程序各工程的 ArchiveTestType 编号在 20-31 段重叠
        /// 但语义不同，传错表会把整类点翻到另一条曲线上。
        /// </param>
        public static GraphTableDocument Build(
            LegacyArchiveDocument document, LegacyTestTypeMapping? mapping = null)
        {
            ArgumentNullException.ThrowIfNull(document);

            LegacyTestTypeMapping typeMapping = mapping ?? LegacyTypeCatalog.Default;
            GraphTableDocument table = new()
            {
                ArchiveName = document.Name,
                Filter = document.Filter,
                OverallLevelSourceTestId = document.Raw.TestGradeBasis,
                Mapping = typeMapping
            };

            BuildTestItems(document, table, typeMapping);
            BuildCalculations(document, table);
            AssignSortNumbers(table);
            AddGlobalDiagnostics(table);
            return table;
        }

        private static void BuildTestItems(
            LegacyArchiveDocument document, GraphTableDocument table, LegacyTestTypeMapping mapping)
        {
            foreach (LegacyTestParam param in document.Raw.TestParams)
            {
                string name = (param.TestName ?? string.Empty).Trim();
                if (!mapping.TryGet(param.TestType, out LegacyTestTypeInfo info))
                {
                    table.Diagnostics.Add(GraphTableDiagnostic.Error(
                        GraphTableDiagnosticCode.UnsupportedTestType,
                        param.TestType.ToString(),
                        name));
                    continue;
                }

                table.TestItems.Add(new GraphTableTestItemRow
                {
                    SourceId = param.Id,
                    SortNumber = param.SortNumber > 0 ? param.SortNumber : 0,
                    Name = name,
                    // 档案里没存名称的行交给向导按「类型名 + 序号」自动命名，有名称的保留原写法
                    IsAutoName = name.Length == 0,
                    Mapping = mapping,
                    TestTypeCode = info.Code,
                    TorqueRange = (param.TorqueRange ?? string.Empty).Trim(),
                    AngleRange = (param.AngleRange ?? string.Empty).Trim(),
                    CompensationK = param.CompensationValueK,
                    CompensationB = param.CompensationValueB,
                    JudgeEnabled = !param.IsIgnore,
                    IsHidden = param.IsHidden,
                    IsEnabled = param.Enable,
                    Levels = MapLevels(param.LevelSettings)
                });
            }
        }

        private static void BuildCalculations(LegacyArchiveDocument document, GraphTableDocument table)
        {
            Dictionary<Guid, GraphTableTestItemRow> testById = table.TestItems
                .GroupBy(r => r.SourceId)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (LegacyCalculateParam param in document.Raw.CalculateTestParams)
            {
                string name = (param.TestName ?? string.Empty).Trim();
                if (!LegacyCalculationTypeCatalog.TryGet(param.CalculateType, out LegacyCalculationTypeInfo calcInfo))
                {
                    // 目录未登记的计算类型（虚位工程多出的类型等）：按 UnsupportedCalculateType 舍弃，行为不变
                    table.Diagnostics.Add(GraphTableDiagnostic.Error(
                        GraphTableDiagnosticCode.UnsupportedCalculateType,
                        param.CalculateType.ToString(),
                        name));
                    continue;
                }

                // CustomFormula 空表达式仍按 ExpressionEmpty 舍弃；增强/查找类型允许无表达式（参考点留给编辑器补）
                if (calcInfo.Kind == LegacyCalculationKind.CustomFormula && param.CalculateExpression is not { Count: > 0 })
                {
                    table.Diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ExpressionEmpty, name));
                    continue;
                }

                GraphTableCalculationRow row = new()
                {
                    SourceId = param.Id,
                    SortNumber = param.SortNumber > 0 ? param.SortNumber : 0,
                    Name = name,
                    IsAutoName = name.Length == 0,
                    CalculateTypeCode = calcInfo.Code,
                    SelectRange = (param.SelectRange ?? string.Empty).Trim(),
                    JudgeRange = (param.JudgeRange ?? string.Empty).Trim(),
                    CompensationK = param.CompensationValueK,
                    CompensationB = param.CompensationValueB,
                    JudgeEnabled = !param.IsIgnore,
                    IsHidden = param.IsHidden,
                    IsEnabled = param.Enable,
                    Levels = MapLevels(param.LevelSettings)
                };

                bool failed = false;
                foreach (LegacySingleExpression single in param.CalculateExpression ?? [])
                {
                    if (single.ExpressionType == 1)
                    {
                        Guid testId = single.Variable?.TestParamId ?? Guid.Empty;
                        if (!testById.ContainsKey(testId))
                        {
                            // 指向计算项、已舍弃的遗留类型或空引用：v1 不支持计算项链
                            // CustomFormula 沿用 CalculationReferenceUnsupported；增强/查找类型报 CalculationChainUnsupported
                            table.Diagnostics.Add(GraphTableDiagnostic.Error(
                                calcInfo.Kind == LegacyCalculationKind.CustomFormula
                                    ? GraphTableDiagnosticCode.CalculationReferenceUnsupported
                                    : GraphTableDiagnosticCode.CalculationChainUnsupported,
                                name));
                            failed = true;
                            break;
                        }

                        row.Tokens.Add(new LegacyExpressionToken
                        {
                            IsVariable = true,
                            TestId = testId,
                            Axis = single.Variable?.ValueAxis ?? 0
                        });
                        continue;
                    }

                    row.Tokens.Add(new LegacyExpressionToken
                    {
                        Text = single.Symbol ?? string.Empty
                    });
                }

                if (failed)
                {
                    continue;
                }

                row.ExpressionPreview = BuildPreview(row, testById);
                table.Calculations.Add(row);
            }
        }

        /// <summary>
        /// 输出排序号统一编排（测试项在前、计算项在后）：
        /// 老程序里测试项与计算项是两张表、各自从 0 起独立编号，但生成后两者都是输出项、共用同一套排序号，
        /// 按表分别补号必然撞号（导入含多行的档案后输出列表出现 1、1，2、2 这样的重复序号）。
        /// 显式序号（&gt; 0）未被占用时原样保留，未赋值（老程序存的 0 / -1）与重号顺延到当前末尾，
        /// 保证整表唯一且不改变老档案的表内先后。
        /// </summary>
        private static void AssignSortNumbers(GraphTableDocument table)
        {
            HashSet<int> used = [];
            int next = 1;

            foreach (GraphTableTestItemRow row in table.TestItems)
            {
                row.SortNumber = TakeSortNumber(row.SortNumber, used, ref next);
            }

            foreach (GraphTableCalculationRow row in table.Calculations)
            {
                row.SortNumber = TakeSortNumber(row.SortNumber, used, ref next);
            }
        }

        /// <summary>取一个全局唯一排序号（显式值优先，冲突/未赋值则顺延）。</summary>
        private static int TakeSortNumber(int explicitNumber, HashSet<int> used, ref int next)
        {
            if (explicitNumber > 0 && used.Add(explicitNumber))
            {
                next = Math.Max(next, explicitNumber + 1);
                return explicitNumber;
            }

            while (used.Contains(next))
            {
                next++;
            }

            used.Add(next);
            int assigned = next;
            next++;
            return assigned;
        }

        private static string BuildPreview(GraphTableCalculationRow row, Dictionary<Guid, GraphTableTestItemRow> testById)
        {
            // 按 (测试项, 轴) 命名：同一测试项的 X 与 Y 引用各自成变量（对齐 converter 与 GetVariableReferences）
            Dictionary<(Guid, int), string> names = [];
            List<string> parts = [];
            foreach (LegacyExpressionToken token in row.Tokens)
            {
                if (!token.IsVariable)
                {
                    parts.Add(token.Text);
                    continue;
                }

                (Guid, int) key = (token.TestId, token.Axis);
                if (!names.TryGetValue(key, out string? variable))
                {
                    variable = LegacyVariableNaming.Get(names.Count);
                    names[key] = variable;
                }

                string axis = token.Axis switch { 1 => " X", 2 => " Y", _ => string.Empty };
                string display = testById.TryGetValue(token.TestId, out GraphTableTestItemRow? source)
                    && !string.IsNullOrWhiteSpace(source.Name)
                        ? $"{variable}({source.Name}{axis})"
                        : variable + axis;
                parts.Add(display);
            }

            return string.Concat(parts);
        }

        private static List<LevelRule> MapLevels(List<LegacyLevelSetting>? settings)
        {
            List<LevelRule> levels = [];
            foreach (LegacyLevelSetting setting in settings ?? [])
            {
                if (string.IsNullOrWhiteSpace(setting.LevelName))
                {
                    continue;
                }

                levels.Add(new LevelRule
                {
                    LevelName = setting.LevelName.Trim(),
                    JudgeRange = (setting.LevelJudgeRange ?? string.Empty).Trim(),
                    SortNumber = setting.LevelSortNumber >= 0 ? setting.LevelSortNumber : levels.Count,
                    Color = ToRgb(setting.LevelShowForeColor, "#000000"),
                    BackgroundColor = ToRgb(setting.LevelShowBackgroundColor, string.Empty)
                });
            }

            levels.Sort((left, right) => left.SortNumber.CompareTo(right.SortNumber));
            return levels;
        }

        /// <summary>#AARRGGBB → #RRGGBB（透明视为「未设置」，返回 fallback）。</summary>
        private static string ToRgb(string? argb, string fallback)
        {
            if (string.IsNullOrWhiteSpace(argb) || argb.Length != 9 || argb[0] != '#')
            {
                return fallback;
            }

            return string.Equals(argb[1..3], "00", StringComparison.OrdinalIgnoreCase)
                ? fallback
                : $"#{argb[3..]}";
        }

        private static void AddGlobalDiagnostics(GraphTableDocument table)
        {
            if (table.TestItems.Count == 0 && table.Calculations.Count == 0)
            {
                table.Diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.NothingToGenerate));
                return;
            }

            if (!table.TestItems.Any(r => r.IsEnabled) && !table.Calculations.Any(r => r.IsEnabled))
            {
                table.Diagnostics.Add(GraphTableDiagnostic.Warning(GraphTableDiagnosticCode.NoEnabledRow));
            }
        }
    }

    /// <summary>
    /// 变量名生成（逐字移植老程序 TestVariable.VariableName 算法：A..Z、AA..，跳过 Flee 保留字）。
    /// 变量名只用于表达式内部与 nodes 的 variables 字典键，但保持与老程序一致便于对照排错。
    /// 公开供向导计算项编辑器宿主预分配新变量名（与生成器同一口径，避免两套命名规则）。
    /// </summary>
    public static class LegacyVariableNaming
    {
        private static readonly HashSet<string> ReservedWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "pi", "sin", "cos", "tan", "asin", "acos", "atan", "atan2",
            "sinh", "cosh", "tanh", "asinh", "acosh", "atanh",
            "exp", "log", "log10", "log2", "sqrt", "cbrt",
            "abs", "sign", "floor", "ceiling", "round", "truncate",
            "max", "min", "pow", "e", "tau", "phi"
        };

        /// <summary>取第 index 个可用变量名（0 → A，25 → Z，26 → AA…）。</summary>
        public static string Get(int index)
        {
            int target = Math.Max(0, index);
            int count = 0;
            for (int candidate = 0; ; candidate++)
            {
                string name = ToLetters(candidate);
                if (ReservedWords.Contains(name))
                {
                    continue;
                }

                if (count == target)
                {
                    return name;
                }

                count++;
            }
        }

        private static string ToLetters(int value)
        {
            System.Text.StringBuilder builder = new();
            int current = value;
            while (current >= 0)
            {
                int remainder = current % 26;
                builder.Insert(0, (char)('A' + remainder));
                current = current / 26 - 1;
            }

            return builder.ToString();
        }
    }
}

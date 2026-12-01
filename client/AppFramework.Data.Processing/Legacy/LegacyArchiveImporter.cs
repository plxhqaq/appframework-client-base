using System.Text.Json;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 一个已解析的老程序档案（对 UI 暴露只读摘要，原始模型留在数据层内部，
    /// 避免主工程绕过转换器直接读旧字段）。
    /// </summary>
    public sealed class LegacyArchiveDocument
    {
        internal LegacyArchive Raw { get; init; } = new();

        /// <summary>档案名称（无名时回退为导出文件内的序号）</summary>
        public string Name => string.IsNullOrWhiteSpace(Raw.ArchiveName) ? $"#{Index + 1}" : Raw.ArchiveName;

        /// <summary>
        /// 下拉选项显示文本（序号 + 名称）。一次导出常含多个档案，同名档案也可能被重复导出，
        /// 加序号才能区分选中的是哪一个；无名档案已带兜底序号，不再重复。
        /// </summary>
        public string DisplayName => string.IsNullOrWhiteSpace(Raw.ArchiveName) ? Name : $"{Index + 1}. {Raw.ArchiveName}";

        /// <summary>在导出文件中的序号（无名档案兜底显示用）</summary>
        public int Index { get; init; }

        /// <summary>测试项数量（导入前概览）</summary>
        public int TestItemCount => Raw.TestParams.Count;

        /// <summary>计算项数量（导入前概览）</summary>
        public int CalculationCount => Raw.CalculateTestParams.Count;

        /// <summary>档案级滤波参数（导入后必须落成滤波节点）</summary>
        public LegacyFilterSettings Filter { get; init; } = LegacyFilterSettings.None;

        /// <summary>老档案测试参数（向导导入时同步到当前档案的模块档案段）</summary>
        public LegacyArchiveTestParameters TestParameters { get; init; } = new();
    }

    /// <summary>档案解析结果（失败时 Archives 为空且带 Error 诊断）。</summary>
    public sealed class LegacyImportResult
    {
        public IReadOnlyList<LegacyArchiveDocument> Archives { get; init; } = [];

        public IReadOnlyList<GraphTableDiagnostic> Diagnostics { get; init; } = [];

        public bool HasErrors => Diagnostics.Any(d => d.Severity == GraphTableSeverity.Error);
    }

    /// <summary>
    /// 老程序导出档案解析器（扭力工程 <c>ExportArchiveModel</c> JSON）。
    /// 兼容顶层数组与单个对象；解析失败转诊断而非抛异常（窗口只显示诊断，不崩）。
    /// </summary>
    public static class LegacyArchiveImporter
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        /// <summary>从文件读取并解析（IO/格式错误都转为诊断）。</summary>
        public static LegacyImportResult LoadFromFile(string path)
        {
            try
            {
                return Parse(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return Failed(ex.Message);
            }
        }

        /// <summary>解析 JSON 文本。</summary>
        public static LegacyImportResult Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return Failed("empty json");
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

                List<LegacyArchive> archives = document.RootElement.ValueKind switch
                {
                    JsonValueKind.Array => JsonSerializer.Deserialize<List<LegacyArchive>>(json, Options) ?? [],
                    JsonValueKind.Object => SingleOrWrapper(document.RootElement, json),
                    _ => []
                };

                if (archives.Count == 0)
                {
                    return new LegacyImportResult
                    {
                        Diagnostics = [GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ImportFailed, "no archive found")]
                    };
                }

                List<LegacyArchiveDocument> documents = [];
                for (int index = 0; index < archives.Count; index++)
                {
                    LegacyArchive archive = archives[index];
                    documents.Add(new LegacyArchiveDocument
                    {
                        Raw = archive,
                        Index = index,
                        Filter = new LegacyFilterSettings
                        {
                            Type = archive.SmoothFilterType,
                            Times = archive.SmoothFilterTimes,
                            WindowSize = archive.SmoothWindowSize,
                            Alpha = archive.SmoothFilterAlpha,
                            CutoffFrequency = archive.SmoothFilterCutoffFrequency
                        },
                        TestParameters = new LegacyArchiveTestParameters
                        {
                            SpeedPos = archive.TestSpeedPos,
                            SpeedNeg = archive.TestSpeedNeg,
                            SpaceSpeedPos = archive.TestSpaceSpeedPos,
                            SpaceSpeedNeg = archive.TestSpaceSpeedNeg,
                            AngleLow = archive.TestAngleLow,
                            AngleHigh = archive.TestAngleHigh,
                            BackPauseTime = archive.TestBackPauseTime,
                            WaitTime = archive.TestWaitTime,
                            SpaceTimes = archive.TestSpaceTimes,
                            TorqueChecked = archive.TestTorqueChecked,
                            TorqueLimitLow = archive.TestTorqueLimitLow,
                            TorqueLimitHigh = archive.TestTorqueLimitHigh,
                            TorqueLimitPercentLow = archive.TestTorqueLimitPercentLow,
                            TorqueLimitPercentHigh = archive.TestTorqueLimitPercentHigh,
                            PositionChangeEnableGo = archive.PositionChange_Enable_Go,
                            PositionChangeXReverseEnableGo = archive.PositionChange_X_Reverse_Enable_Go,
                            PositionChangeTorqueGo = archive.PositionChange_Torque_Go,
                            PositionChangePositionGo = archive.PositionChange_Position_Go,
                            PositionChangeXTheoryPositionGo = archive.PositionChange_X_TheoryPosition_Go,
                            StartCheckEnableZero = archive.StartCheckEnable_Zero,
                            StartCheckTorqueZero = archive.StartCheckTorque_Zero,
                            StartCheckAngleZero = archive.StartCheckAngle_Zero,
                            StartCheckEnableTestStart = archive.StartCheckEnable_TestStart,
                            StartCheckTorqueTestStart = archive.StartCheckTorque_TestStart,
                            ReductionRatioNumerator = ToReductionRatio(archive.ReductionratioNumerator),
                            ReductionRatioDenominator = ToReductionRatio(archive.ReductionratioDenominator),
                            DegInterval = archive.DegInterval,
                            IsIgnoreOrigin = archive.IsIgnoreOrigin,
                            IsIgnoreMutationAngle = archive.IsIgnoreMutationAngle,
                            AngleMutationInterval = archive.AngleMutationInterval
                        }
                    });
                }

                return new LegacyImportResult { Archives = documents };
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                return Failed(ex.Message);
            }
        }

        private static List<LegacyArchive> SingleOrWrapper(JsonElement root, string json)
        {
            // 兼容 { "Archives": [...] } 这类包一层的导出文件
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Array
                    && property.Name.Contains("Archive", StringComparison.OrdinalIgnoreCase))
                {
                    return JsonSerializer.Deserialize<List<LegacyArchive>>(property.Value.GetRawText(), Options) ?? [];
                }
            }

            LegacyArchive? single = JsonSerializer.Deserialize<LegacyArchive>(json, Options);
            return single is null ? [] : [single];
        }

        /// <summary>老程序减速比为 double，新档案段为 int：四舍五入并收敛到 1..1000（ConfigRange 同界）。</summary>
        private static int ToReductionRatio(double value)
            => Math.Clamp((int)Math.Round(value), 1, 1000);

        private static LegacyImportResult Failed(string detail) => new()
        {
            Diagnostics = [GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ImportFailed, detail)]
        };
    }
}

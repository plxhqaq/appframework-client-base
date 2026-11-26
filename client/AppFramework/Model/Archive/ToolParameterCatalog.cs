using AppFramework.Data.Processing.Abstractions;

namespace AppFramework.Model.Archive
{
    /// <summary>
    /// 数据处理工具参数目录（UI 层静态登记，契约来自各工具 Description；
    /// 参数描述符类型随工具程序集分发：<see cref="ToolParameterDescriptor"/>）。
    /// 新增工具未登记时编辑器优先取工具自带描述符（GetParameterDescriptors），
    /// 均未提供时回退通用键值对编辑，待参数稳定后再补充登记。
    /// </summary>
    public static class ToolParameterCatalog
    {
        /// <summary>
        /// 获取工具的参数描述符列表；未登记工具返回空列表（编辑器走通用键值编辑）。
        /// </summary>
        /// <param name="toolId">工具唯一标识（注册表 ToolId）</param>
        public static IReadOnlyList<ToolParameterDescriptor> GetParameters(string toolId)
        {
            return Catalog.TryGetValue(toolId, out IReadOnlyList<ToolParameterDescriptor>? parameters)
                ? parameters
                : [];
        }

        private static readonly Dictionary<string, IReadOnlyList<ToolParameterDescriptor>> Catalog = new(StringComparer.Ordinal)
        {
            ["Filter.MovingAverage"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "windowSize",
                    DisplayNameKey = "ARC_Param_windowSize",
                    Kind = ToolParameterKind.Integer,
                    DefaultValue = 3,
                    Hint = "奇数，默认 3"
                },
                new ToolParameterDescriptor
                {
                    Key = "times",
                    DisplayNameKey = "ARC_Param_times",
                    Kind = ToolParameterKind.Integer,
                    DefaultValue = 1,
                    Hint = "默认 1"
                }
            ],
            ["Filter.LowPass"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "alpha",
                    DisplayNameKey = "ARC_Param_alpha",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.2,
                    Hint = "0~1，越小滤波越强"
                },
                new ToolParameterDescriptor
                {
                    Key = "times",
                    DisplayNameKey = "ARC_Param_times",
                    Kind = ToolParameterKind.Integer,
                    DefaultValue = 1,
                    Hint = "默认 1"
                }
            ],
            ["Filter.Butterworth"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "cutoffFrequency",
                    DisplayNameKey = "ARC_Param_cutoffFrequency",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 10.0,
                    Hint = "Hz，默认 10"
                },
                new ToolParameterDescriptor
                {
                    Key = "sampleRate",
                    DisplayNameKey = "ARC_Param_sampleRate",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1000.0,
                    Hint = "Hz，默认 1000"
                },
                new ToolParameterDescriptor
                {
                    Key = "times",
                    DisplayNameKey = "ARC_Param_times",
                    Kind = ToolParameterKind.Integer,
                    DefaultValue = 1,
                    Hint = "默认 1"
                }
            ],
            ["Curve.Merge"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "mergeMode",
                    DisplayNameKey = "ARC_Param_mergeMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Concatenate",
                    Options = ["Concatenate", "SortMerge", "Overwrite"],
                    Hint = "Concatenate 顺序拼接 / SortMerge 按X排序合并 / Overwrite 重叠段覆盖（后到曲线覆盖）"
                },
                new ToolParameterDescriptor
                {
                    Key = "deduplicateTolerance",
                    DisplayNameKey = "ARC_Param_deduplicateTolerance",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "X 重合容差，默认 0；仅 SortMerge/Overwrite 生效",
                    VisibleWhenKey = "mergeMode",
                    VisibleWhenValues = "SortMerge,Overwrite"
                }
            ],
            ["Curve.Interpolate"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "queryAxis",
                    DisplayNameKey = "ARC_Param_queryAxis",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Y",
                    Options = ["Y", "X"],
                    Hint = "目标值所在的轴：Y=由Y查X输出X；X=由X查Y输出Y"
                },
                new ToolParameterDescriptor
                {
                    Key = "targetValue",
                    DisplayNameKey = "ARC_Param_targetValue",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0
                }
            ],
            ["Curve.CoordinateEnhanced"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "queryAxis",
                    DisplayNameKey = "ARC_Param_queryAxis",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Y",
                    Options = ["Y", "X"],
                    Hint = "目标值所在的轴：Y=由Y查X输出X；X=由X查Y输出Y"
                },
                new ToolParameterDescriptor
                {
                    Key = "targetValue",
                    DisplayNameKey = "ARC_Param_targetValue",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "相对参考点的目标值，如 10 表示参考点坐标+10"
                }
            ],
            ["Curve.InflectionPoint"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "concavity",
                    DisplayNameKey = "ARC_Param_concavity",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Concave",
                    Options = ["Concave", "Convex"]
                },
                new ToolParameterDescriptor
                {
                    Key = "descending",
                    DisplayNameKey = "ARC_Param_descending",
                    Kind = ToolParameterKind.Boolean,
                    DefaultValue = false
                },
                new ToolParameterDescriptor
                {
                    Key = "range",
                    DisplayNameKey = "ARC_Param_range",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "X 限定区间，如 [0,5]"
                },
                new ToolParameterDescriptor
                {
                    Key = "yRange",
                    DisplayNameKey = "ARC_Param_yRange",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "Y 限定区间，如 [0.1,0.5]"
                }
            ],
            ["Curve.LocalExtrema"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "type",
                    DisplayNameKey = "ARC_Param_type",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Peak",
                    Options = ["Peak", "Valley"]
                },
                new ToolParameterDescriptor
                {
                    Key = "range",
                    DisplayNameKey = "ARC_Param_range",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "X 限定区间，如 [0,5]"
                },
                new ToolParameterDescriptor
                {
                    Key = "yRange",
                    DisplayNameKey = "ARC_Param_yRange",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "Y 限定区间，如 [0.1,0.5]"
                }
            ],
            ["Curve.SectionStatistics"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "axis",
                    DisplayNameKey = "ARC_Param_axis",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Y",
                    Options = ["X", "Y"]
                },
                new ToolParameterDescriptor
                {
                    Key = "statistic",
                    DisplayNameKey = "ARC_Param_statistic",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Max",
                    Options = ["Max", "Min", "Average", "MaxAbs", "First", "Last", "Median", "PeakToPeak", "StdDev", "RMS", "AbsAverage", "CV", "Integral", "Slope", "Count"]
                },
                new ToolParameterDescriptor
                {
                    Key = "range",
                    DisplayNameKey = "ARC_Param_range",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "统计区间，如 [0,5]，可多段"
                }
            ],
            ["Curve.SectionStatisticsEnhanced"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "axis",
                    DisplayNameKey = "ARC_Param_axis",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Y",
                    Options = ["X", "Y"]
                },
                new ToolParameterDescriptor
                {
                    Key = "statistic",
                    DisplayNameKey = "ARC_Param_statistic",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Max",
                    Options = ["Max", "Min", "Average", "MaxAbs", "First", "Last", "Median", "PeakToPeak", "StdDev", "RMS", "AbsAverage", "CV", "Integral", "Slope", "Count"]
                },
                new ToolParameterDescriptor
                {
                    Key = "range",
                    DisplayNameKey = "ARC_Param_range",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "相对参考点的统计区间，如 [-10,10] 表示参考点±10，可多段"
                }
            ],
            ["Curve.OtsuThreshold"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "range",
                    DisplayNameKey = "ARC_Param_range",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "参与统计的 X 区间，如 [0,5]"
                }
            ],
            ["Math.Expression"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "expression",
                    DisplayNameKey = "ARC_Param_expression",
                    Kind = ToolParameterKind.Expression,
                    DefaultValue = "",
                    Hint = "Flee 表达式，如 a*0.5+Sqrt(b)，支持 .NET Math 函数（PascalCase）"
                },
                new ToolParameterDescriptor
                {
                    Key = "variables",
                    DisplayNameKey = "ARC_Param_variables",
                    Kind = ToolParameterKind.VariableMap,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "表达式变量名 → 直接上游节点名；点/曲线变量可选 X/Y 取值轴，曲线变量逐点求值输出曲线"
                }
            ],
            ["Output.CurveDisplay"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "curveColor",
                    DisplayNameKey = "ARC_Param_curveColor",
                    Kind = ToolParameterKind.Color,
                    DefaultValue = "#E67E22"
                },
                new ToolParameterDescriptor
                {
                    Key = "showOnChart",
                    DisplayNameKey = "ARC_Param_showOnChart",
                    Kind = ToolParameterKind.Boolean,
                    DefaultValue = true
                },
                new ToolParameterDescriptor
                {
                    Key = "judgeMode",
                    DisplayNameKey = "ENV_JudgeMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Off",
                    Options = ["Off", "Equation", "Points", "StandardCurve"],
                    Hint = "曲线包络判定模式：Off=仅显示不判定、Equation=上下限为表达式、Points=上下限为点集、StandardCurve=导入标样曲线按范围/上下限生成点集包络（运行时仅读已存点集）"
                },
                new ToolParameterDescriptor
                {
                    Key = "showEnvelope",
                    DisplayNameKey = "ENV_ShowEnvelope",
                    Kind = ToolParameterKind.Boolean,
                    DefaultValue = false,
                    Hint = "在图表以虚线叠加显示上下限包络线"
                },
                new ToolParameterDescriptor
                {
                    Key = "envelopeColor",
                    DisplayNameKey = "ENV_EnvelopeColor",
                    Kind = ToolParameterKind.Color,
                    DefaultValue = "#8E44AD",
                    VisibleWhenKey = "showEnvelope",
                    VisibleWhenValues = "True",
                    Hint = "包络虚线颜色"
                },
                new ToolParameterDescriptor
                {
                    Key = "stdLimitMode",
                    DisplayNameKey = "ENV_StdLimitMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Offset",
                    Options = ["Offset", "Percent"],
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "StandardCurve",
                    Hint = "上下限算法：Offset=标样Y±偏移量（绝对量）、Percent=标样Y×(1±百分比)"
                },
                new ToolParameterDescriptor
                {
                    Key = "stdUpperValue",
                    DisplayNameKey = "ENV_StdUpperValue",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0,
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "StandardCurve",
                    Hint = "上限偏移量（Offset）或上限百分比%（Percent），≥0"
                },
                new ToolParameterDescriptor
                {
                    Key = "stdLowerValue",
                    DisplayNameKey = "ENV_StdLowerValue",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0,
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "StandardCurve",
                    Hint = "下限偏移量（Offset）或下限百分比%（Percent），≥0"
                },
                new ToolParameterDescriptor
                {
                    Key = "standardCurveFile",
                    DisplayNameKey = "ENV_StandardCurveFile",
                    Kind = ToolParameterKind.File,
                    DefaultValue = "",
                    FileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "StandardCurve",
                    Hint = "标样曲线 CSV（仅编辑期生成包络时读取，运行时不再依赖）"
                },
                new ToolParameterDescriptor
                {
                    Key = "detectionRange",
                    DisplayNameKey = "ENV_DetectionRange",
                    Kind = ToolParameterKind.Range,
                    DefaultValue = "",
                    IsOptional = true,
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "StandardCurve",
                    Hint = "检测范围，可多段：[0,5];[8,10]；超出标样 X 范围的段无效果"
                },
                new ToolParameterDescriptor
                {
                    Key = "upperExpression",
                    DisplayNameKey = "ENV_UpperExpression",
                    Kind = ToolParameterKind.Expression,
                    DefaultValue = "",
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "Equation",
                    Hint = "上限表达式（Flee，自变量名 x）"
                },
                new ToolParameterDescriptor
                {
                    Key = "lowerExpression",
                    DisplayNameKey = "ENV_LowerExpression",
                    Kind = ToolParameterKind.Expression,
                    DefaultValue = "",
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "Equation",
                    Hint = "下限表达式（Flee，自变量名 x）"
                },
                new ToolParameterDescriptor
                {
                    Key = "upperPoints",
                    DisplayNameKey = "ENV_UpperPoints",
                    Kind = ToolParameterKind.PointList,
                    DefaultValue = "",
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "Points,StandardCurve",
                    Hint = "上限点集 x,y;x,y（可导入/下载模板；StandardCurve 模式为生成结果）"
                },
                new ToolParameterDescriptor
                {
                    Key = "lowerPoints",
                    DisplayNameKey = "ENV_LowerPoints",
                    Kind = ToolParameterKind.PointList,
                    DefaultValue = "",
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "Points,StandardCurve",
                    Hint = "下限点集 x,y;x,y（可导入/下载模板；StandardCurve 模式为生成结果）"
                },
                new ToolParameterDescriptor
                {
                    Key = "interpolation",
                    DisplayNameKey = "ENV_Interpolation",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Clamp",
                    Options = ["Clamp", "Linear", "Step"],
                    VisibleWhenKey = "judgeMode",
                    VisibleWhenValues = "Points,StandardCurve",
                    Hint = "点集在 X 区间内的界值插值方式（区间外钳制）"
                },
                new ToolParameterDescriptor
                {
                    Key = "tolerance",
                    DisplayNameKey = "ENV_Tolerance",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0,
                    Hint = "容差：包络带外再放宽的量（0=严格按包络）"
                }
            ],
            ["Persist.DataSink"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "saveScreenshot",
                    DisplayNameKey = "ARC_Param_saveScreenshot",
                    Kind = ToolParameterKind.Boolean,
                    // 默认关闭：截图体积远大于测试数据本身，日产量 3000 时两张 PNG 会使每轮数据超过 2.5MB，
                    // 在 472GB 磁盘上无法撑到 180 天存储期限。现场确实需要证据截图时再手动开启。
                    DefaultValue = false
                }
            ],
            ["Persist.CurveSink"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "exportXlsx",
                    DisplayNameKey = "ARC_Param_exportXlsx",
                    Kind = ToolParameterKind.Boolean,
                    DefaultValue = true
                }
            ],
            ["Correct.Value"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "mode",
                    DisplayNameKey = "ARC_Param_mode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Linear",
                    Options = ["None", "Offset", "Scale", "Linear", "Auto"],
                    Hint = "None 不校正 / Offset=v+B / Scale=v*K / Linear=v*K+B / Auto 按测量值与目标值自动拟合并保存"
                },
                new ToolParameterDescriptor
                {
                    Key = "k",
                    DisplayNameKey = "ARC_Param_k",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1.0,
                    Hint = "默认 1",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Scale,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "b",
                    DisplayNameKey = "ARC_Param_b",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "默认 0",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Offset,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "measurements",
                    DisplayNameKey = "ARC_Param_measurements",
                    Kind = ToolParameterKind.DoubleList,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "自动校正用：逐条添加测量值",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Auto"
                },
                new ToolParameterDescriptor
                {
                    Key = "targets",
                    DisplayNameKey = "ARC_Param_targets",
                    Kind = ToolParameterKind.DoubleList,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "自动校正用：逐条添加目标值（与测量值按顺序对应；仅一个目标值时广播到全部测量值）",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Auto"
                }
            ],
            ["Correct.Point"] =
            [
                new ToolParameterDescriptor
                {
                    Key = "xMode",
                    DisplayNameKey = "ARC_Param_xMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Linear",
                    Options = ["None", "Offset", "Scale", "Linear", "Auto"],
                    Hint = "X 轴独立设置（同校正方式）"
                },
                new ToolParameterDescriptor
                {
                    Key = "xK",
                    DisplayNameKey = "ARC_Param_xK",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1.0,
                    Hint = "默认 1",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Scale,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "xB",
                    DisplayNameKey = "ARC_Param_xB",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "默认 0",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Offset,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "yMode",
                    DisplayNameKey = "ARC_Param_yMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Linear",
                    Options = ["None", "Offset", "Scale", "Linear", "Auto"],
                    Hint = "Y 轴独立设置（同校正方式）"
                },
                new ToolParameterDescriptor
                {
                    Key = "yK",
                    DisplayNameKey = "ARC_Param_yK",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1.0,
                    Hint = "默认 1",
                    VisibleWhenKey = "yMode",
                    VisibleWhenValues = "Scale,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "yB",
                    DisplayNameKey = "ARC_Param_yB",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "默认 0",
                    VisibleWhenKey = "yMode",
                    VisibleWhenValues = "Offset,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "measurePoints",
                    DisplayNameKey = "ARC_Param_measurePoints",
                    Kind = ToolParameterKind.PointList,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "自动校正用：逐条添加测量点（x,y）",
                    VisibleWhenKey = "xMode,yMode",
                    VisibleWhenValues = "Auto"
                },
                new ToolParameterDescriptor
                {
                    Key = "targetPoints",
                    DisplayNameKey = "ARC_Param_targetPoints",
                    Kind = ToolParameterKind.PointList,
                    DefaultValue = null,
                    IsOptional = true,
                    Hint = "自动校正用：逐条添加目标点（x,y）（与测量点按顺序对应；仅一个目标点时广播）",
                    VisibleWhenKey = "xMode,yMode",
                    VisibleWhenValues = "Auto"
                }
            ],
            ["Correct.Curve"] =
            [
                // X 轴默认 None：存量档案没有 xMode 键，读默认值即保持「只校正 Y」的旧行为；
                // X / Y 两轴各自独立一组方式与参数，互不影响。
                new ToolParameterDescriptor
                {
                    Key = "xMode",
                    DisplayNameKey = "ARC_Param_xMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "None",
                    Options = ["None", "Offset", "Scale", "Linear", "Auto"],
                    Hint = "X 轴：None 不校正 / Offset=x+B / Scale=x*K / Linear=x*K+B / Auto 按下方 X 轴目标/实测曲线文件拟合并保存"
                },
                new ToolParameterDescriptor
                {
                    Key = "xK",
                    DisplayNameKey = "ARC_Param_xK",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1.0,
                    Hint = "默认 1",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Scale,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "xB",
                    DisplayNameKey = "ARC_Param_xB",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "默认 0",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Offset,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "xTargetFile",
                    DisplayNameKey = "ARC_Param_xTargetFile",
                    Kind = ToolParameterKind.File,
                    DefaultValue = null,
                    IsOptional = true,
                    FileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
                    Hint = "X 轴自动校正用：目标曲线 CSV（Time,X,Y 或 X,Y），按索引与实测曲线的 X 配对",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Auto"
                },
                new ToolParameterDescriptor
                {
                    Key = "xMeasureFiles",
                    DisplayNameKey = "ARC_Param_xMeasureFiles",
                    Kind = ToolParameterKind.FileList,
                    DefaultValue = null,
                    IsOptional = true,
                    FileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
                    Hint = "X 轴自动校正用：逐条添加实测曲线 CSV（点数需与目标曲线一致）",
                    VisibleWhenKey = "xMode",
                    VisibleWhenValues = "Auto"
                },
                new ToolParameterDescriptor
                {
                    Key = "mode",
                    DisplayNameKey = "ARC_Param_yMode",
                    Kind = ToolParameterKind.Enum,
                    DefaultValue = "Linear",
                    Options = ["None", "Offset", "Scale", "Linear", "Auto"],
                    Hint = "None 不校正 / Offset=v+B / Scale=v*K / Linear=v*K+B / Auto 按实测曲线与目标曲线自动拟合并保存"
                },
                new ToolParameterDescriptor
                {
                    Key = "k",
                    DisplayNameKey = "ARC_Param_k",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 1.0,
                    Hint = "默认 1",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Scale,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "b",
                    DisplayNameKey = "ARC_Param_b",
                    Kind = ToolParameterKind.Double,
                    DefaultValue = 0.0,
                    Hint = "默认 0",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Offset,Linear"
                },
                new ToolParameterDescriptor
                {
                    Key = "targetFile",
                    DisplayNameKey = "ARC_Param_targetFile",
                    Kind = ToolParameterKind.File,
                    DefaultValue = null,
                    IsOptional = true,
                    FileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
                    Hint = "自动校正用：目标曲线 CSV（Time,X,Y 或 X,Y）",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Auto"
                },
                new ToolParameterDescriptor
                {
                    Key = "measureFiles",
                    DisplayNameKey = "ARC_Param_measureFile",
                    Kind = ToolParameterKind.FileList,
                    DefaultValue = null,
                    IsOptional = true,
                    FileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
                    Hint = "自动校正用：逐条添加实测曲线 CSV（Time,X,Y 或 X,Y）",
                    VisibleWhenKey = "mode",
                    VisibleWhenValues = "Auto"
                }
            ]
        };
    }
}

using System.Globalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 浮点数精度收敛：按档案「浮点数精度」开关，把持久化载荷内的全部浮点
    /// 用 <see cref="Math.Round(double, int)"/> 收敛到指定小数位（消除 IEEE754 尾差；
    /// 实际测量精度远低于 double 的 15~17 位有效数字，多出的位只是误差）。
    /// <para>
    /// 返回全新载荷而不是就地改值：载荷里的曲线数组/点/测试项结果与
    /// <see cref="GraphExecutionResult"/> 共享同一批对象，就地取整会连带污染
    /// 工位界面显示（本设置不改界面显示值；上传载荷由 ResultUploadPayloadAssembler
    /// 按同一口径单独取整）。
    /// </para>
    /// </summary>
    public static class SavedValueRounding
    {
        /// <summary>默认保存小数位数（与 <c>TestProfile.SavedValueDecimalPlaces</c> 初始值一致）</summary>
        public const int DefaultDecimalPlaces = 5;

        /// <summary>允许的最小小数位数（0 = 取整到整数）</summary>
        public const int MinDecimalPlaces = 0;

        /// <summary>允许的最大小数位数（覆盖 pF 等小单位测量结果，按十进制表示取整）</summary>
        public const int MaxDecimalPlaces = 20;

        /// <summary>
        /// 按指定小数位取整载荷（位数先按 <see cref="MinDecimalPlaces"/>..<see cref="MaxDecimalPlaces"/> 收敛）。
        /// </summary>
        /// <param name="payload">原始载荷（不被修改）</param>
        /// <param name="decimalPlaces">小数位数</param>
        public static PersistencePayload Apply(PersistencePayload payload, int decimalPlaces)
        {
            ArgumentNullException.ThrowIfNull(payload);

            int digits = ClampDecimalPlaces(decimalPlaces);
            return new PersistencePayload
            {
                Version = payload.Version,
                SavedAt = payload.SavedAt,
                OverallOk = payload.OverallOk,
                OverallLevel = payload.OverallLevel,
                ModuleId = payload.ModuleId,
                OperatorName = payload.OperatorName,
                ItemResults = [.. payload.ItemResults.Select(item => RoundTestItem(item, digits))],
                Entries = [.. payload.Entries.Select(entry => RoundEntry(entry, digits))],
            };
        }

        /// <summary>小数位数按允许区间收敛（脏数据/控件越界值不会让 Math.Round 抛异常）</summary>
        public static int ClampDecimalPlaces(int decimalPlaces)
            => Math.Clamp(decimalPlaces, MinDecimalPlaces, MaxDecimalPlaces);

        /// <summary>
        /// 单值取整（NaN/±Infinity 原样保留：非有限值没有小数的概念，
        /// 记录本应保存原始标记而不是被改写成 0）。
        /// </summary>
        public static double Round(double value, int decimalPlaces)
        {
            if (!double.IsFinite(value))
            {
                return value;
            }
            int digits = ClampDecimalPlaces(decimalPlaces);
            if (digits <= 15)
            {
                return Math.Round(value, digits);
            }
            // Math.Round(double,int) 上限 15 位；更高位数改按十进制表示格式化再解析，避免抛 ArgumentOutOfRange
            return double.Parse(value.ToString("F" + digits, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        /// <summary>可空值取整（null 保持 null；供上传载荷等共享此口径的调用方复用）</summary>
        public static double? RoundNullable(double? value, int decimalPlaces)
            => value.HasValue ? Round(value.Value, decimalPlaces) : null;

        /// <summary>测试项结果取整副本（判定值/点输出 X、Y/标注点；判定结果与文案原样保留）</summary>
        private static TestItemResult RoundTestItem(TestItemResult item, int digits) => new()
        {
            ItemName = item.ItemName,
            IsSuccess = item.IsSuccess,
            Error = item.Error,
            Value = RoundNullable(item.Value, digits),
            IsOk = item.IsOk,
            Level = item.Level,
            LevelTextColor = item.LevelTextColor,
            LevelBackgroundColor = item.LevelBackgroundColor,
            Marker = RoundPoint(item.Marker, digits),
            MarkerVisible = item.MarkerVisible,
            MarkerShowLabel = item.MarkerShowLabel,
            MarkerColor = item.MarkerColor,
            MarkerLabelColor = item.MarkerLabelColor,
            // 非数值字段原样搬运：老结构「计算值」后缀与图表标点筛选都依赖这两项
            MarkerSourceToolId = item.MarkerSourceToolId,
            IsCalculatedItem = item.IsCalculatedItem,
            XValue = RoundNullable(item.XValue, digits),
            YValue = RoundNullable(item.YValue, digits),
            OutputAxis = item.OutputAxis,
            IsJudged = item.IsJudged,
            XLabel = item.XLabel,
            YLabel = item.YLabel,
            ValueLabel = item.ValueLabel,
            StringValue = item.StringValue,
            SortNumber = item.SortNumber,
            NodeId = item.NodeId,
            IsHidden = item.IsHidden,
            ShouldPersist = item.ShouldPersist,
            Unit = item.Unit,
            MinValue = RoundNullable(item.MinValue, digits),
            MaxValue = RoundNullable(item.MaxValue, digits),
            Remark = item.Remark,
            ElapsedMs = RoundNullable(item.ElapsedMs, digits),
        };

        /// <summary>持久化条目取整副本（曲线/点集重建新实例，不动共享的上游数组）</summary>
        private static PersistenceEntry RoundEntry(PersistenceEntry entry, int digits) => new()
        {
            SourceName = entry.SourceName,
            Kind = entry.Kind,
            ExportToXlsx = entry.ExportToXlsx,
            // 时间轴是采集时间戳不是测量值：原样继承，不跟 X/Y 一起取整（否则老结构导出的时间列会被改精度）
            Curve = entry.Curve is null
                ? null
                : new CurveData(
                    [.. entry.Curve.X.Select(value => Round(value, digits))],
                    [.. entry.Curve.Y.Select(value => Round(value, digits))],
                    entry.Curve.Time),
            Points = entry.Points?.Select(point => RoundPoint(point, digits)).ToList(),
            Value = RoundNullable(entry.Value, digits),
            StringValue = entry.StringValue,
            TestItem = entry.TestItem is null ? null : RoundTestItem(entry.TestItem, digits),
        };

        /// <summary>坐标点取整（X/Y/时间轴同口径）</summary>
        private static CurvePoint RoundPoint(CurvePoint point, int digits)
            => new(Round(point.X, digits), Round(point.Y, digits), Round(point.Time, digits));

        /// <summary>可空坐标点取整（null 保持 null）</summary>
        private static CurvePoint? RoundPoint(CurvePoint? point, int digits)
            => point is { } p ? RoundPoint(p, digits) : null;
    }
}

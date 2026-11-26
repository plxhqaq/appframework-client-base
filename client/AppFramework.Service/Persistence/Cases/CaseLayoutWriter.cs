using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 按目标存盘结构把一条明细数据写到磁盘（框架通用能力）。
    /// <para>
    /// 当前结构复用实时存盘链路（<see cref="TestDataFileWriter.WriteRun"/>），目录层级/去重/汇总口径与生产完全一致；
    /// 老结构委托 <see cref="LegacyTestDataFileWriter"/> 复刻老程序 5 类产物。
    /// </para>
    /// </summary>
    public static class CaseLayoutWriter
    {
        /// <summary>
        /// 写入一条明细数据。
        /// </summary>
        /// <param name="target">目标存盘结构</param>
        /// <param name="targetRoot">目标导出根目录</param>
        /// <param name="archiveName">档案名（空 → 「无档案」）</param>
        /// <param name="stationNumber">工位号</param>
        /// <param name="serialNumber">产品序列号</param>
        /// <param name="recordTime">测试完成时间（取自被导入数据）</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="inputs">数据链输入（老结构还原原始曲线时需要）</param>
        /// <param name="chartPng">图表 PNG（可为 null）</param>
        /// <param name="panelPng">工位面板 PNG（可为 null）</param>
        /// <param name="legacySchema">老结构曲线文件规格（目标为老结构时必填）</param>
        /// <param name="adapter">模块曲线适配器（老结构拼回原始曲线时需要；可为 null）</param>
        /// <param name="warnings">非致命问题（已本地化文案，追加写）</param>
        /// <returns>本次写入的运行目录</returns>
        /// <exception cref="InvalidOperationException">目标为老结构但缺少模块曲线文件规格</exception>
        public static string Write(
            CaseStorageLayout target,
            string targetRoot,
            string? archiveName,
            int stationNumber,
            string serialNumber,
            DateTime recordTime,
            PersistencePayload payload,
            IReadOnlyDictionary<string, CurveData> inputs,
            byte[]? chartPng,
            byte[]? panelPng,
            CaseCurveFileSchema? legacySchema,
            ICaseCurveAdapter? adapter,
            IList<string>? warnings = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
            ArgumentNullException.ThrowIfNull(payload);
            ArgumentNullException.ThrowIfNull(inputs);

            if (target == CaseStorageLayout.Legacy)
            {
                if (legacySchema is null)
                {
                    throw new InvalidOperationException("老结构导出需要模块提供 CaseCurveFileSchema（目录名/文件名格式/列头）。");
                }

                return LegacyTestDataFileWriter.Write(
                    targetRoot, archiveName, stationNumber, serialNumber, recordTime,
                    payload, inputs, adapter, legacySchema, panelPng, warnings);
            }

            return TestDataFileWriter.WriteRun(
                new TestRunFileContext
                {
                    RootPath = targetRoot,
                    ArchiveName = archiveName,
                    StationNumber = stationNumber,
                    SerialNumber = serialNumber,
                    RecordTime = recordTime,
                    WriteRollingSummaries = false
                },
                payload,
                PersistenceContentKind.All,
                chartPng,
                panelPng);
        }
    }
}

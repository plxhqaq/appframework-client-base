namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 明细数据的存盘结构（老程序 / 当前程序）。
    /// 框架据此决定「从哪找总曲线」与「按哪种目录层级写盘」，具体文件名/列头由模块适配器提供。
    /// </summary>
    public enum CaseStorageLayout
    {
        /// <summary>
        /// 老程序存盘结构：{档案}\{N}#工位\测试结果\{SN}，无日期目录，产物为
        /// 运行轮次_{n}.csv / 运行轮次_{n}_原始数据.csv / 图像存档\运行轮次_{n}.png /
        /// 数据图片合成文件\运行轮次{n}.xlsx / {SN}_汇总数据.csv。
        /// </summary>
        Legacy = 0,

        /// <summary>
        /// 当前程序存盘结构：{档案}\{yyyy}\{MM}\{dd}\{N}#工位\测试结果\{SN}，
        /// 曲线/点/数值/详细数据分目录 + 图像存档 + 汇总 CSV + 数据图片合成 xlsx。
        /// </summary>
        Current = 1
    }
}

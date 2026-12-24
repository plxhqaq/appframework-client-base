using AppFramework.Core.IO;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 截图 PNG 写入器。
    /// 在 {runDirectory}\{图像存档目录} 下写入图表截图与工位面板截图。
    /// </summary>
    internal static class ScreenshotFileWriter
    {
        /// <summary>
        /// 写截图文件（图表.png / 工位.png，有截图时才创建图像存档目录）
        /// </summary>
        public static void Write(string runDirectory, byte[]? chartPng, byte[]? panelPng)
        {
            if (chartPng is null && panelPng is null)
            {
                return;
            }

            string folder = Path.Combine(runDirectory, WriterHelpers.ImagesFolderName);
            FileIo.CreateDirectory(folder);
            if (chartPng is not null)
            {
                FileIo.WriteAllBytes(Path.Combine(folder, WriterHelpers.ChartImageName), chartPng);
            }
            if (panelPng is not null)
            {
                FileIo.WriteAllBytes(Path.Combine(folder, WriterHelpers.PanelImageName), panelPng);
            }
        }
    }
}

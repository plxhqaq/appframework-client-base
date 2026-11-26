using System.Diagnostics;
using System.IO;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.UI.Notifications;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 文档展示层的公共口径：交系统默认程序打开、体积/哈希/时间格式化。
    /// <para>
    /// 文档页 VM（列表动作）与阅读窗 VM（“用系统程序打开”）都要用同一套行为与文案，
    /// 原先这几段是页面 VM 的私有方法，独立出阅读窗后抽到此处，避免两处各写一份而错误提示口径分叉。
    /// </para>
    /// </summary>
    internal static class DocumentOpener
    {
        /// <summary>
        /// 交系统默认程序打开（PDF/HTML/Office 等富格式走这条路：客户端不内置 Office/浏览器渲染）。
        /// 失败只提示 + 记日志，不抛：这是用户动作的收尾，不该把异常再抛回命令管线。
        /// </summary>
        public static void OpenExternal(string path, INotificationService notification)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"调用系统程序打开文档失败：{ex.Message}", ex, "Documents", category: LogCategory.UserAction);
                notification.Warning(string.Format(LanguageManager.Instance["DO_OpenWithFailed"], ex.Message));
            }
        }

        /// <summary>字节数 → 人读体积（0 B / 12 KB / 1.5 MB），与列表摘要、阅读区元信息同一口径。</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }

            string[] units = ["B", "KB", "MB", "GB", "TB"];
            int index = 0;
            double value = bytes;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return string.Format(index == 0 ? "{0:0} {1}" : "{0:0.##} {1}", value, units[index]);
        }

        /// <summary>文件内容 sha256 前 8 位（读不动时给占位符“—”，不让元信息行整体失败）。</summary>
        public static string ShortHashOf(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                byte[] hash = System.Security.Cryptography.SHA256.HashData(stream);
                return Convert.ToHexString(hash)[..8].ToLowerInvariant();
            }
            catch
            {
                return "—";
            }
        }

        /// <summary>文件最后写入时间（取不到给占位符“—”）。</summary>
        public static string LastWriteText(string path)
        {
            try
            {
                return new FileInfo(path).LastWriteTime.ToString("yyyy-MM-dd HH:mm");
            }
            catch
            {
                return "—";
            }
        }
    }
}

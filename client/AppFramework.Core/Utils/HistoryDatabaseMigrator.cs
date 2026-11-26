using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 历史记录（SQLite）库文件搬移助手：供软件设置页在用户修改库目录时搬文件（连 -wal/-shm 一起），
    /// 避免改完打开的是空库、历史记录「消失」。
    /// 研发阶段不做启动期旧库迁移（无生产现场，旧库由人工删除），故本类只保留搬文件能力；
    /// 全部尽力而为：任一步失败都只记日志、不抛出，绝不因搬文件问题阻断启动。
    /// </summary>
    public static class HistoryDatabaseMigrator
    {
        private const string LogSource = "Database";

        /// <summary>
        /// 把主库文件连同 -wal/-shm 旁文件从 sourceFile 迁到 targetFile（含建目标目录）。
        /// 目标同名文件已存在则不覆盖（返回 false 交由调用方提示）。跨卷时退化为「复制后删源」。
        /// </summary>
        /// <param name="sourceFile">源主库绝对路径。</param>
        /// <param name="targetFile">目标主库绝对路径。</param>
        /// <returns>主库文件是否被成功搬移。</returns>
        public static bool MoveDatabaseFiles(string sourceFile, string targetFile)
        {
            if (string.IsNullOrWhiteSpace(sourceFile) || string.IsNullOrWhiteSpace(targetFile) || PathsEqual(sourceFile, targetFile))
            {
                return false;
            }

            if (!File.Exists(sourceFile))
            {
                return false;
            }

            string? targetDir = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            if (File.Exists(targetFile))
            {
                AppLogger.Warn($"目标已存在同名历史库，未覆盖：{targetFile}", LogSource, category: LogCategory.Data);
                return false;
            }

            // 主库 + WAL/SHM 旁文件一并搬移；旁文件缺失属正常（非 WAL 模式或已 checkpoint）。
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                string src = sourceFile + suffix;
                string dst = targetFile + suffix;
                if (File.Exists(src))
                {
                    TryMove(src, dst);
                }
            }

            return true;
        }

        /// <summary>移动单个文件，跨卷或权限受限时退化为复制后删源；失败仅记日志、不抛。</summary>
        private static void TryMove(string src, string dst)
        {
            try
            {
                File.Move(src, dst);
            }
            catch (IOException)
            {
                // 跨卷移动会抛 IOException，退化为复制 + 删除
                try
                {
                    File.Copy(src, dst, overwrite: false);
                    File.Delete(src);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"搬移数据库文件失败：{src} → {dst} :: {ex.Message}", LogSource, category: LogCategory.Data);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"搬移数据库文件失败：{src} → {dst} :: {ex.Message}", LogSource, category: LogCategory.Data);
            }
        }

        private static bool PathsEqual(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}

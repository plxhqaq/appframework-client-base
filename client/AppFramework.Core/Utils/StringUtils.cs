namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 字符串与路径工具（从已废弃的 NormalUtils 拆出，承载实际有调用方的活方法）。
    /// </summary>
    public static class StringUtils
    {
        /// <summary>
        /// 判断路径/URL 是否合法（支持 pack:// URI、http/https/ftp 网络地址、本地文件存在性检查）。
        /// </summary>
        public static bool UrlChecked(string path)
        {
            bool result = false;
            try
            {
                if (!string.IsNullOrEmpty(path))
                {
                    // 检查是否为资源路径 (通常以pack://application:开头)
                    if (path.StartsWith("pack://application:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Uri.IsWellFormedUriString(path, UriKind.Absolute))
                        {
                            result = true;
                        }
                    }
                    // 检查是否为网络路径
                    else if (Uri.IsWellFormedUriString(path, UriKind.Absolute))
                    {
                        // 确保URL有有效的方案
                        Uri uri = new(path);
                        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFtp || uri.Scheme == Uri.UriSchemeFtps)
                        {
                            result = true;
                        }
                    }
                    // 检查是否为文件路径
                    else
                    {
                        string filePath = path;
                        // 如果是相对路径，尝试转换为绝对路径
                        if (!Path.IsPathRooted(filePath))
                        {
                            // 相对路径相对于应用程序目录
                            string appDir = AppDomain.CurrentDomain.BaseDirectory;
                            filePath = Path.Combine(appDir, filePath);
                        }
                        if (File.Exists(filePath))
                        {
                            result = true;
                        }
                    }
                }
            }
            catch (Exception)
            {
                result = false;
            }
            return result;
        }
    }
}

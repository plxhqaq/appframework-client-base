namespace AppFramework.Hardware.Android;

/// <summary>解析 <c>adb devices -l</c> 的文本输出。</summary>
internal static class AdbDeviceListing
{
    /// <summary>仅当显式序列号忽略大小写精确匹配且状态为 device 时返回 true。</summary>
    internal static bool ContainsOnlineDevice(string output, string serialNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serialNumber);
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 2
                && fields[0].Equals(serialNumber, StringComparison.OrdinalIgnoreCase)
                && fields[1].Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

namespace AppFramework.Service.Profile.Models
{
    /// <summary>
    /// 档案系统选项。
    /// </summary>
    public sealed class ProfileOptions
    {
        /// <summary>
        /// 档案存储目录（相对应用目录或绝对路径），默认 "Data\\Profiles"
        /// </summary>
        public string BaseDirectory { get; set; } = Path.Combine("Data", "Profiles");
    }
}

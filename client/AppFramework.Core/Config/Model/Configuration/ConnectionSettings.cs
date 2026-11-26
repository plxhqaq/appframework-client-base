using AppFramework.Core.Config.Interface;
using AppFramework.Core.Utils;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 连接设置。仅承载本地数据库连接；
    /// 硬件类连接（PLC/扫码枪/工位）见 <see cref="HardwareSettings"/>，
    /// 上传类配置（MES/IoT/Mqtt）各自独立保存（MesApi/IoTApi/MqttApi.json）。
    /// </summary>
    [ConfigFile("ConnectionSettings")]
    public class ConnectionSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        #region 数据库连接设置

        public DatabaseType DatabaseType { get; set; } = DatabaseType.Sqlite;

        /// <summary>
        /// 数据库连接串。SQLite 默认写占位符形式 <c>Data Source=%APPROOT%\Data\Database\AppDataBase.db</c>：
        /// 历史记录库落在应用根目录下的 Data 主目录（与用户/系统盘分离），占位符由 <see cref="AppPathPlaceholder"/>
        /// 在连库前实时展开，使同一份配置换机/换安装盘符仍成立。用户可改成任意绝对路径。
        /// </summary>
        public string DatabaseConnectionString { get; set; } = AppPathPlaceholder.DefaultSqliteConnectionString;

        #endregion

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);

        public IEnumerable<string> Validate()
        {
            if (string.IsNullOrWhiteSpace(DatabaseConnectionString))
                yield return "DatabaseConnectionString 不能为空";
        }
    }

    public enum DatabaseType
    {
        Sqlite = 0,
        PostgreSql = 1,
        MySql = 2,
        SqlServer = 3,
    }
}

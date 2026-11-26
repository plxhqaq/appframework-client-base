using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Client.Tests.Data
{
    /// <summary>
    /// 阶段 A1/A6 护栏：运行期数据统一收敛到 <c>{app}\Data</c> 主目录
    /// （<c>Database/History/Payload/Profiles/Logs/Resources/Avatar</c> 子目录）。
    /// 只要有人把某个出厂默认值改回应用根或别处，这里就会红灯——
    /// 避免「日志、档案、库、存盘」各写一处默认值、后续再漂移。
    /// 系统库有意<b>不</b>进 Data：账号必须留在 C 盘用户目录，卸载/换安装目录都不受影响。
    /// </summary>
    public sealed class DataLayoutTests
    {
        /// <summary>Data 下的用途子目录绝对路径。</summary>
        private static readonly string[] DataSubdirectories =
        [
            AppPathPlaceholder.DefaultDatabaseDirectory,
            AppPathPlaceholder.DefaultHistoryDirectory,
            AppPathPlaceholder.DefaultPayloadDirectory,
            AppPathPlaceholder.DefaultProfilesDirectory,
            AppPathPlaceholder.DefaultLogsDirectory,
            AppPathPlaceholder.DefaultResourcesDirectory,
            AppPathPlaceholder.DefaultAvatarDirectory,
        ];

        [Fact]
        public void EnsureDataDirectories_CreatesLayoutSubdirectories()
        {
            AppPathPlaceholder.EnsureDataDirectories();

            Assert.True(Directory.Exists(AppPathPlaceholder.DataRootDirectory));
            foreach (string directory in DataSubdirectories)
            {
                Assert.True(Directory.Exists(directory), $"缺少数据子目录：{directory}");
            }
        }

        [Fact]
        public void DefaultPaths_AllLiveUnderDataRoot()
        {
            // DataRoot 必须是「应用根\Data」，各子目录必须都在其下，不允许任何一条游离到应用根/系统盘
            Assert.Equal(Path.Combine(AppPathPlaceholder.AppRootDirectory, "Data"), AppPathPlaceholder.DataRootDirectory);
            foreach (string directory in DataSubdirectories)
            {
                Assert.StartsWith(AppPathPlaceholder.DataRootDirectory + Path.DirectorySeparatorChar,
                    directory, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void LogOptions_Unconfigured_ResolvesToDataLogs()
        {
            // 日志默认目录不再出现 {app}\Log 字面量
            Assert.Equal(AppPathPlaceholder.DefaultLogsDirectory, new LogOptions().ResolveDirectory());
            // 显式配置的目录保持原样（用户自定义路径不受统一目录改造影响）
            Assert.Equal(Path.GetFullPath("D:\\CustomLogs"),
                new LogOptions { Directory = "D:\\CustomLogs" }.ResolveDirectory());
        }

        [Fact]
        public void ProfileOptions_Default_IsDataProfiles()
        {
            // 相对应用根的 Data\Profiles；由 ProfileManager 解析为绝对路径
            Assert.Equal(Path.Combine("Data", "Profiles"), new ProfileOptions().BaseDirectory);
        }

        [Fact]
        public void SoftwareSettings_DefaultSaveFilePath_IsPortablePayloadToken()
        {
            SoftwareSettings settings = new();

            // 配置里存占位符（换机/换盘符不失效），展开后正好落在 Data\Payload
            Assert.StartsWith(AppPathPlaceholder.AppRootToken, settings.SaveFilePath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(AppPathPlaceholder.DefaultPayloadDirectory,
                AppPathPlaceholder.Resolve(settings.SaveFilePath));
        }

        [Fact]
        public void ConfigOptions_DefaultBaseDatabaseDirectory_IsDataDatabase()
        {
            Assert.Equal(AppPathPlaceholder.DefaultDatabaseDirectory, ConfigOptions.DefaultBaseDatabaseDirectory);
        }

        [Fact]
        public void DefaultSqliteConnectionString_ResolvesToDefaultDatabaseFilePath()
        {
            // 出厂连接串用占位符书写，解析后等于「应用根\Data\Database\AppDataBase.db」
            Assert.Equal(AppPathPlaceholder.DefaultDatabaseFilePath,
                AppPathPlaceholder.GetDataSource(AppPathPlaceholder.DefaultSqliteConnectionString));

            // 用户手填的绝对路径原样保留（不做任何改写）
            Assert.Equal("D:\\Custom\\a.db",
                AppPathPlaceholder.GetDataSource("Data Source=D:\\Custom\\a.db"));
        }

        [Fact]
        public void TempAndRuntimeAssetPaths_AreSeparatedFromData()
        {
            // 临时内容统一在 {app}\Temp，不得混进 Data（否则卸载/备份边界会被污染）
            Assert.Equal(Path.Combine(AppPathPlaceholder.AppRootDirectory, "Temp"),
                AppPathPlaceholder.TempRootDirectory);
            Assert.False(AppPathPlaceholder.TempRootDirectory.StartsWith(
                AppPathPlaceholder.DataRootDirectory, StringComparison.OrdinalIgnoreCase));

            // PythonScripts 与头像都属于 Data 下的运行期资源
            Assert.Equal(Path.Combine(AppPathPlaceholder.DataRootDirectory, "PythonScripts"),
                AppPathPlaceholder.DefaultPythonScriptsDirectory);
            Assert.Equal(Path.Combine(AppPathPlaceholder.DataRootDirectory, "Resources", "Avatar"),
                AppPathPlaceholder.DefaultAvatarDirectory);
        }

        [Fact]
        public void CreateTempSubdirectory_LivesUnderTempRoot_AndIsRemovable()
        {
            // 导出打包等一次性中间产物必须落在 {app}\Temp 下（可随卸载/清理整体删除）
            string directory = AppPathPlaceholder.CreateTempSubdirectory("LayoutTest");
            try
            {
                Assert.True(Directory.Exists(directory));
                Assert.StartsWith(AppPathPlaceholder.TempRootDirectory + Path.DirectorySeparatorChar,
                    directory, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void SystemDatabase_IsOutsideAppDataRoot()
        {
            // 系统库固定在 %LocalAppData%\AppFramework\System，绝不能落进 {app}\Data（否则卸载丢账号）
            Assert.StartsWith(AppPathPlaceholder.SystemRootDirectory,
                AppPathPlaceholder.SystemDatabaseFilePath, StringComparison.OrdinalIgnoreCase);
            Assert.False(AppPathPlaceholder.SystemDatabaseFilePath.StartsWith(
                AppPathPlaceholder.DataRootDirectory, StringComparison.OrdinalIgnoreCase));
        }
    }
}

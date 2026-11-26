using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AppFramework.Data.EF
{
    /// <summary>
    /// EF Core 设计时工厂：供 <c>dotnet ef migrations add</c> 等工具在无法从运行环境获取 DbContext 时创建实例。
    /// 使用内存 SQLite 连接串（设计时仅需建表 SQL 不需真实数据）。
    /// </summary>
    public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            DbContextOptionsBuilder<AppDbContext> optionsBuilder = new();
            optionsBuilder.UseSqlite("Data Source=DesignTimeTemp.db");
            return new AppDbContext(optionsBuilder.Options);
        }
    }
}

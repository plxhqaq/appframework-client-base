using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AppFramework.Data.EF.System
{
    /// <summary>
    /// 系统库的设计时上下文工厂：供 <c>dotnet ef migrations add ... --context SystemDbContext</c> 使用。
    /// 用临时绝对路径（而非内存库）：设计时只需生成建表 SQL，不碰真实的 %LocalAppData% 系统库。
    /// </summary>
    public sealed class SystemDbContextDesignTimeFactory : IDesignTimeDbContextFactory<SystemDbContext>
    {
        public SystemDbContext CreateDbContext(string[] args)
        {
            DbContextOptionsBuilder<SystemDbContext> optionsBuilder = new();
            optionsBuilder.UseSqlite("Data Source=DesignTimeSystemTemp.db");
            return new SystemDbContext(optionsBuilder.Options);
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SenseFace.Infrastructure.Persistence;

/// <summary>Permite a las herramientas EF Core crear el DbContext en design time (migrations).</summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=SignosControlAsistencia;User Id=sa;Password=12345678;TrustServerCertificate=True;")
            .Options;
        return new AppDbContext(options);
    }
}

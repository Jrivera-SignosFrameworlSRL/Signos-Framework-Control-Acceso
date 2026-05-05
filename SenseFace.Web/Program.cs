using Serilog;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Extensions;
using SenseFace.Services.Extensions;
using SenseFace.Web;
using SenseFace.Web.Hubs;
using SenseFace.Web.Notifications;

var builder = WebApplication.CreateBuilder(args);

// Carpeta de logs junto al ejecutable (funciona en dev y en producción)
var logsBase = Path.Combine(AppContext.BaseDirectory, "logs");
Directory.CreateDirectory(logsBase);

builder.Host.UseSerilog((ctx, lc) =>
{
    lc.ReadFrom.Configuration(ctx.Configuration)
      // Log general de todo el sistema
      .WriteTo.File(
          path: Path.Combine(logsBase, "senseface-.log"),
          rollingInterval: Serilog.RollingInterval.Day,
          retainedFileCountLimit: 30,
          encoding: System.Text.Encoding.UTF8,
          outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
      // Log exclusivo del servidor ADMS (protocolo dispositivo)
      .WriteTo.Logger(sub => sub
          .Filter.ByIncludingOnly(e =>
              e.Properties.TryGetValue("SourceContext", out var sc) &&
              sc.ToString().Contains("SenseFace.AdmsServer"))
          .WriteTo.File(
              path: Path.Combine(logsBase, "adms-.log"),
              rollingInterval: Serilog.RollingInterval.Day,
              retainedFileCountLimit: 30,
              encoding: System.Text.Encoding.UTF8,
              outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}"));
});

var connStr = builder.Configuration.GetConnectionString("Default")
    ?? "Server=localhost;Database=SignosControlAsistencia;User Id=sa;Password=12345678;TrustServerCertificate=True;";

builder.Services
    .AddInfrastructure(connStr)
    .AddApplicationServices();

builder.Services
    .AddSignalR()
    .Services
    .AddScoped<IAttendanceNotifier, SignalRNotifier>()
    .AddScoped<IEnrollmentNotifier, EnrollmentNotifier>()
    .AddScoped<IAdmsEventBus, AdmsEventBus>()
    .AddHostedService<AdmsBackgroundService>()
    .AddControllersWithViews();

var app = builder.Build();

app.Services.ApplyMigrations();

app.UseStaticFiles();
app.UseRouting();

app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.MapHub<AttendanceHub>("/hubs/attendance");

app.Run("http://0.0.0.0:5085");

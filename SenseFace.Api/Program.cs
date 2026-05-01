using SenseFace.Api.Hubs;
using SenseFace.Api.Notifications;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Extensions;
using SenseFace.Services.Extensions;

var builder = WebApplication.CreateBuilder(args);

var connStr = builder.Configuration.GetConnectionString("Default")
    ?? "Server=localhost;Database=SenseFaceDB;User Id=sa;Password=12345678;TrustServerCertificate=True;";

builder.Services
    .AddInfrastructure(connStr)
    .AddApplicationServices()
    .AddSignalR()
    .Services
    .AddScoped<IAttendanceNotifier, SignalRNotifier>()
    .AddControllers();

var app = builder.Build();

// Auto-migrate on startup (dev convenience; use EF migrations in production)
app.Services.ApplyMigrations();

app.MapControllers();
app.MapHub<AttendanceHub>("/hubs/attendance");

app.Run("http://+:5000");

using SenseFace.Host;
using SenseFace.Host.Hubs;
using SenseFace.Host.Notifications;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Extensions;
using SenseFace.Services.Extensions;

var builder = WebApplication.CreateBuilder(args);

// ── Cadena de conexión ──────────────────────────────────────────────────────
var connStr = builder.Configuration.GetConnectionString("Default")
    ?? "Server=localhost;Database=SenseFaceDB;User Id=sa;Password=12345678;TrustServerCertificate=True;";

// ── Servicios ───────────────────────────────────────────────────────────────
builder.Services
    .AddInfrastructure(connStr)
    .AddApplicationServices();

builder.Services
    .AddSignalR()
    .Services
    .AddScoped<IAttendanceNotifier, SignalRNotifier>()
    .AddScoped<IEnrollmentNotifier, EnrollmentNotifier>()
    .AddControllers();

// ADMS TcpListener corre en background dentro del mismo proceso
builder.Services.AddHostedService<AdmsBackgroundService>();

// ── Build ───────────────────────────────────────────────────────────────────
var app = builder.Build();

// Auto-migrate (conveniente para POC)
app.Services.ApplyMigrations();

app.MapControllers();
app.MapHub<AttendanceHub>("/hubs/attendance");

// Ruta de prueba rápida
app.MapGet("/", () => Results.Ok(new
{
    adms  = "tcp://10.8.12.67:8080",
    api   = "http://10.8.12.67:5000",
    signalr = "http://10.8.12.67:5000/hubs/attendance"
}));

// Escuchar en todas las interfaces para que el dispositivo en :8080 pueda llegar al servidor
app.Run("http://0.0.0.0:5000");

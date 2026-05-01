using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SenseFace.AdmsServer;
namespace SenseFace.Host;

/// <summary>
/// Levanta el AdmsHttpServer (TcpListener :8080) como IHostedService.
/// Usa IServiceScopeFactory para resolver IAttendanceService (Scoped) desde un Singleton.
/// </summary>
public sealed class AdmsBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<AdmsBackgroundService> logger,
    ILogger<AdmsHttpServer> serverLogger) : BackgroundService
{
    private AdmsHttpServer? _server;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _server = new AdmsHttpServer(scopeFactory, serverLogger, port: 8080);
        _server.Start();

        stoppingToken.Register(() =>
        {
            _server.Stop();
            logger.LogInformation("AdmsBackgroundService detenido.");
        });

        return Task.CompletedTask;
    }
}

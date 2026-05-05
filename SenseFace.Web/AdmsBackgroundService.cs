using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SenseFace.AdmsServer;

namespace SenseFace.Web;

public sealed class AdmsBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<AdmsHttpServer> serverLogger) : BackgroundService
{
    private AdmsHttpServer? _server;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _server = new AdmsHttpServer(scopeFactory, serverLogger, port: 8085);
        _server.Start();

        stoppingToken.Register(() => _server.Stop());

        return Task.CompletedTask;
    }
}

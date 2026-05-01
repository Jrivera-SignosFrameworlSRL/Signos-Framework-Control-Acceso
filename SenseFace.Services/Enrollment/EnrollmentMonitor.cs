using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SenseFace.Domain.Entities;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Services.Enrollment;

/// <summary>
/// Loop principal del enrolamiento:
///   • Procesa requests Pending lanzando los comandos iniciales (DATA USER + DATA QUERY).
///   • Para requests CommandSent, reenvía DATA QUERY FINGERTMP cada 20s.
///   • Detecta nueva huella en BD comparando contra el snapshot inicial → marca Completed.
///   • Marca Failed los que pasan 60s sin completar.
/// Ejecuta cada 5s.
/// </summary>
public sealed class EnrollmentMonitor(
    IServiceScopeFactory scopeFactory,
    ILogger<EnrollmentMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan EnrollmentTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan QueryInterval     = TimeSpan.FromSeconds(20);

    private sealed record TrackingState(int InitialBioCount, int ExpectedFid, DateTime LastQueryAt);

    private readonly ConcurrentDictionary<int, TrackingState> _tracking = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("EnrollmentMonitor iniciado.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingRequestsAsync(stoppingToken);
                await PollActiveRequestsAsync(stoppingToken);
                await TimeoutStaleRequestsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "EnrollmentMonitor: error en ciclo de polling.");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessPendingRequestsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db      = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<EnrollmentService>();

        var pending = await db.EnrollmentRequests
            .Include(r => r.Employee)
            .Where(r => r.Status == EnrollmentStatus.Pending)
            .ToListAsync(ct);

        foreach (var req in pending)
        {
            try
            {
                logger.LogInformation("EnrollmentMonitor: procesando request {Id} para empleado {Name}",
                    req.Id, req.EmployeeName);

                var initialCount = await db.Biometrics
                    .CountAsync(b => b.EmployeeId == req.EmployeeId
                                  && b.Type       == BiometricType.Fingerprint, ct);
                var nextFid = await service.GetNextFingerIndexAsync(req.EmployeeId, ct);

                await service.EnqueueInitialCommandsAsync(req, ct);

                _tracking[req.Id] = new TrackingState(initialCount, nextFid, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "EnrollmentMonitor: error procesando request {Id}", req.Id);
            }
        }
    }

    /// <summary>
    /// Para cada request en CommandSent: comprueba si ya llegó una huella nueva (count creció)
    /// → marca Completed; si no, y han pasado >= 20s desde el último DATA QUERY, encola otro.
    /// </summary>
    private async Task PollActiveRequestsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db       = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service  = scope.ServiceProvider.GetRequiredService<EnrollmentService>();
        var notifier = scope.ServiceProvider.GetRequiredService<IEnrollmentNotifier>();

        var active = await db.EnrollmentRequests
            .Include(r => r.Employee)
            .Where(r => r.Status == EnrollmentStatus.CommandSent)
            .ToListAsync(ct);

        foreach (var req in active)
        {
            if (req.Employee is null) continue;

            // Snapshot inicial si el server reinició y perdimos el tracking
            if (!_tracking.TryGetValue(req.Id, out var state))
            {
                var initialCount = await db.Biometrics
                    .CountAsync(b => b.EmployeeId == req.EmployeeId
                                  && b.Type       == BiometricType.Fingerprint, ct);
                var fid = await service.GetNextFingerIndexAsync(req.EmployeeId, ct);
                state = new TrackingState(initialCount, fid, req.RequestedAt);
                _tracking[req.Id] = state;
            }

            // ¿Llegó nueva huella?
            var currentCount = await db.Biometrics
                .CountAsync(b => b.EmployeeId == req.EmployeeId
                              && b.Type       == BiometricType.Fingerprint, ct);
            if (currentCount > state.InitialBioCount)
            {
                req.Status     = EnrollmentStatus.Completed;
                req.EnrolledAt = DateTime.UtcNow;
                req.Notes      = "Enrolamiento completado. Huella registrada correctamente.";
                await db.SaveChangesAsync(ct);

                logger.LogInformation("Enrolamiento {Id} completado: PIN={ZkId} (huellas {Old}→{New})",
                    req.Id, req.Employee.ZkUserId, state.InitialBioCount, currentCount);

                await notifier.NotifyStatusAsync(req.Id, req.Status.ToString(), req.Notes!, ct);
                _tracking.TryRemove(req.Id, out _);

                _ = Task.Run(() => ReplicateAsync(req.EmployeeId, req.DeviceSerial, ct), ct);
                continue;
            }

            // ¿Toca reintento?
            if (DateTime.UtcNow - state.LastQueryAt >= QueryInterval)
            {
                await service.EnqueueFingerprintQueryAsync(
                    req.DeviceSerial, req.Employee.ZkUserId, state.ExpectedFid, ct);
                _tracking[req.Id] = state with { LastQueryAt = DateTime.UtcNow };
            }
        }
    }

    /// <summary>
    /// Marca como Failed las solicitudes en CommandSent o Pending que llevan más
    /// del tiempo de timeout sin haberse completado.
    /// </summary>
    private async Task TimeoutStaleRequestsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db       = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var notifier = scope.ServiceProvider.GetRequiredService<IEnrollmentNotifier>();

        var cutoff = DateTime.UtcNow - EnrollmentTimeout;
        var stale = await db.EnrollmentRequests
            .Where(r => (r.Status == EnrollmentStatus.CommandSent
                      || r.Status == EnrollmentStatus.Pending)
                     && r.RequestedAt < cutoff)
            .ToListAsync(ct);

        foreach (var req in stale)
        {
            req.Status = EnrollmentStatus.Failed;
            req.Notes  = "Tiempo agotado: no se detectó la huella en el dispositivo (60s).";
            logger.LogWarning("EnrollmentMonitor: timeout request {Id} (empleado {EmpId})",
                req.Id, req.EmployeeId);
            _tracking.TryRemove(req.Id, out _);
        }

        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            foreach (var req in stale)
                await notifier.NotifyStatusAsync(req.Id, req.Status.ToString(), req.Notes!, ct);
        }
    }

    /// <summary>Replica al resto de dispositivos en background.</summary>
    private async Task ReplicateAsync(int employeeId, string sourceSerial, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<EnrollmentService>();
            await service.ReplicateToAllDevicesAsync(employeeId, sourceSerial, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error replicando empleado {EmpId} desde SN={SN}",
                employeeId, sourceSerial);
        }
    }
}

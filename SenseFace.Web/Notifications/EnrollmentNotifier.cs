using Microsoft.AspNetCore.SignalR;
using SenseFace.Domain.Interfaces;
using SenseFace.Web.Hubs;

namespace SenseFace.Web.Notifications;

public sealed class EnrollmentNotifier(IHubContext<AttendanceHub> hub) : IEnrollmentNotifier
{
    public Task NotifyStatusAsync(int requestId, string status, string notes, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("EnrollmentStatus", new { requestId, status, notes }, ct);

    public Task NotifyBiometricsUpdatedAsync(int employeeId, int biometricsCount, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("BiometricsUpdated", new { employeeId, biometricsCount }, ct);
}

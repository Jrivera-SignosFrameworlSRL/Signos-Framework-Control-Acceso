using Microsoft.AspNetCore.SignalR;
using SenseFace.Domain.DTOs;
using SenseFace.Domain.Interfaces;
using SenseFace.Web.Hubs;

namespace SenseFace.Web.Notifications;

public sealed class SignalRNotifier(IHubContext<AttendanceHub> hub) : IAttendanceNotifier
{
    public Task NotifyNewAttendanceAsync(AttLogDto log, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("NewAttendance", log, ct);
}

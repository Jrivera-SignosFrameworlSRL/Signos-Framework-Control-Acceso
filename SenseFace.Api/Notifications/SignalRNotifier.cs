using Microsoft.AspNetCore.SignalR;
using SenseFace.Api.Hubs;
using SenseFace.Domain.DTOs;
using SenseFace.Domain.Interfaces;

namespace SenseFace.Api.Notifications;

/// <summary>Bridges IAttendanceNotifier to the SignalR hub broadcast.</summary>
public sealed class SignalRNotifier(IHubContext<AttendanceHub> hub) : IAttendanceNotifier
{
    public Task NotifyNewAttendanceAsync(AttLogDto log, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync("NewAttendance", log, ct);
}

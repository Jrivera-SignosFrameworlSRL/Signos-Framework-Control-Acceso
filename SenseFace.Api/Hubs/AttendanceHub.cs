using Microsoft.AspNetCore.SignalR;

namespace SenseFace.Api.Hubs;

/// <summary>
/// SignalR hub — clients subscribe to the "attendance" group.
/// Server pushes events via IAttendanceNotifier -> SignalRNotifier.
/// </summary>
public sealed class AttendanceHub : Hub
{
    // Clients connect to /hubs/attendance and listen for "NewAttendance" events
}

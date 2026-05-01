using SenseFace.Domain.DTOs;

namespace SenseFace.Domain.Interfaces;

/// <summary>Abstracts the SignalR push so AdmsServer has no dependency on ASP.NET Core.</summary>
public interface IAttendanceNotifier
{
    Task NotifyNewAttendanceAsync(AttLogDto log, CancellationToken ct = default);
}

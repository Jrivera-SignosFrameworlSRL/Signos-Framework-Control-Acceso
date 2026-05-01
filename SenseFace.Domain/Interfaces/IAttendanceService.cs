using SenseFace.Domain.DTOs;
using SenseFace.Domain.Entities;

namespace SenseFace.Domain.Interfaces;

public interface IAttendanceService
{
    Task<AttendanceLog> SaveLogAsync(string zkUserId, DateTime punchTime, int verifyMode, int inOutStatus, string? deviceSerial, CancellationToken ct = default);
    Task<IReadOnlyList<AttLogDto>> GetTodayAsync(CancellationToken ct = default);
}

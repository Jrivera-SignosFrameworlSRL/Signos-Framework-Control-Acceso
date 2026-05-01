using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SenseFace.Domain.DTOs;
using SenseFace.Domain.Entities;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Services;

public sealed class AttendanceService(
    AppDbContext db,
    IAttendanceNotifier notifier,
    ILogger<AttendanceService> logger) : IAttendanceService
{
    public async Task<AttendanceLog> SaveLogAsync(
        string zkUserId,
        DateTime punchTime,
        int verifyMode,
        int inOutStatus,
        string? deviceSerial,
        CancellationToken ct = default)
    {
        var employee = await db.Employees
            .FirstOrDefaultAsync(e => e.ZkUserId == zkUserId, ct);

        var device = deviceSerial is not null
            ? await db.Devices.FirstOrDefaultAsync(d => d.SerialNumber == deviceSerial, ct)
            : null;

        var log = new AttendanceLog
        {
            ZkUserId    = zkUserId,
            EmployeeId  = employee?.Id,
            DeviceId    = device?.Id,
            PunchTime   = punchTime,
            VerifyMode  = (VerifyMode)verifyMode,
            InOutStatus = (InOutStatus)inOutStatus
        };

        db.AttendanceLogs.Add(log);
        await db.SaveChangesAsync(ct);

        var dto = MapToDto(log, employee, device);
        await notifier.NotifyNewAttendanceAsync(dto, ct);

        logger.LogInformation("Attendance saved: ZkUser={ZkUser} At={PunchTime}", zkUserId, punchTime);

        return log;
    }

    public async Task<IReadOnlyList<AttLogDto>> GetTodayAsync(CancellationToken ct = default)
    {
        var today = DateTime.UtcNow.Date;
        return await db.AttendanceLogs
            .Include(a => a.Employee)
            .Include(a => a.Device)
            .Where(a => a.PunchTime >= today && a.PunchTime < today.AddDays(1))
            .OrderByDescending(a => a.PunchTime)
            .Select(a => MapToDto(a, a.Employee, a.Device))
            .ToListAsync(ct);
    }

    private static AttLogDto MapToDto(AttendanceLog log, Employee? emp, Device? dev) =>
        new(log.Id,
            log.ZkUserId,
            emp?.Name,
            log.PunchTime,
            log.VerifyMode.ToString(),
            log.InOutStatus.ToString(),
            dev?.Name,
            log.ReceivedAt);
}

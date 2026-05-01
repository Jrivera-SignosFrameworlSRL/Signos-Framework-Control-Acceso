using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Web.Controllers;

public sealed class AttendanceController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var logs = await db.AttendanceLogs
            .Include(a => a.Employee)
            .Include(a => a.Device)
            .OrderByDescending(a => a.PunchTime)
            .Take(500)
            .ToListAsync();
        return View(logs);
    }

    [HttpGet]
    public async Task<IActionResult> GetJson(CancellationToken ct)
    {
        var today = DateTime.UtcNow.Date;
        var logs  = await db.AttendanceLogs
            .Include(a => a.Employee)
            .Include(a => a.Device)
            .Where(a => a.PunchTime >= today)
            .OrderByDescending(a => a.PunchTime)
            .Select(a => new {
                a.Id,
                ZkUserId     = a.ZkUserId,
                EmployeeName = a.Employee != null ? a.Employee.Name : "-",
                PunchTime    = a.PunchTime.ToString("yyyy-MM-dd HH:mm:ss"),
                VerifyMode   = a.VerifyMode.ToString(),
                InOutStatus  = a.InOutStatus.ToString(),
                DeviceName   = a.Device != null ? a.Device.Name : "-"
            })
            .ToListAsync(ct);
        return Json(logs);
    }
}

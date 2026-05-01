using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Infrastructure.Persistence;
using SenseFace.Web.Models;

namespace SenseFace.Web.Controllers;

public sealed class HomeController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var today = DateTime.UtcNow.Date;
        var vm = new DashboardViewModel
        {
            TotalDevices      = await db.Devices.CountAsync(),
            ActiveDevices     = await db.Devices.CountAsync(d => d.IsActive),
            TotalEmployees    = await db.Employees.CountAsync(e => e.IsActive),
            AttendanceToday   = await db.AttendanceLogs.CountAsync(a => a.PunchTime >= today),
            LastPunch         = await db.AttendanceLogs.OrderByDescending(a => a.ReceivedAt)
                                    .Select(a => (DateTime?)a.ReceivedAt).FirstOrDefaultAsync(),
            RecentLogs        = await db.AttendanceLogs
                                    .Include(a => a.Employee)
                                    .Include(a => a.Device)
                                    .Where(a => a.PunchTime >= today)
                                    .OrderByDescending(a => a.PunchTime)
                                    .Take(10)
                                    .ToListAsync()
        };
        return View(vm);
    }
}

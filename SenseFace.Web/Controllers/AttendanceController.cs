using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Infrastructure.Persistence;
using System.Text;

namespace SenseFace.Web.Controllers;

public sealed class AttendanceController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // Precargar lista de empleados para el filtro
        var employees = await db.Employees
            .OrderBy(e => e.Name)
            .Select(e => new { e.Id, e.Name })
            .ToListAsync(ct);
        ViewBag.Employees = employees;
        return View();
    }

    // GET /Attendance/GetJson?from=2025-01-01&to=2025-01-31&employeeId=5
    [HttpGet]
    public async Task<IActionResult> GetJson(
        DateTime? from,
        DateTime? to,
        int? employeeId,
        CancellationToken ct)
    {
        var query = db.AttendanceLogs
            .Include(a => a.Employee)
            .Include(a => a.Device)
            .AsQueryable();

        if (from.HasValue)
            query = query.Where(a => a.PunchTime >= from.Value.Date);

        if (to.HasValue)
            query = query.Where(a => a.PunchTime < to.Value.Date.AddDays(1));

        if (employeeId.HasValue)
            query = query.Where(a => a.EmployeeId == employeeId.Value);

        var logs = await query
            .OrderByDescending(a => a.PunchTime)
            .Take(1000)
            .Select(a => new {
                a.Id,
                ZkUserId     = a.ZkUserId,
                EmployeeName = a.Employee != null ? a.Employee.Name : "-",
                PunchTime    = a.PunchTime.ToString("yyyy-MM-dd HH:mm:ss"),
                VerifyMode   = a.VerifyMode.ToString(),
                DeviceName   = a.Device != null ? a.Device.Name : "-",
                ReceivedAt   = a.ReceivedAt.ToString("HH:mm:ss")
            })
            .ToListAsync(ct);

        return Json(logs);
    }

    // GET /Attendance/ExportCsv?from=...&to=...&employeeId=...
    [HttpGet]
    public async Task<IActionResult> ExportCsv(
        DateTime? from,
        DateTime? to,
        int? employeeId,
        CancellationToken ct)
    {
        var query = db.AttendanceLogs
            .Include(a => a.Employee)
            .Include(a => a.Device)
            .AsQueryable();

        if (from.HasValue)
            query = query.Where(a => a.PunchTime >= from.Value.Date);

        if (to.HasValue)
            query = query.Where(a => a.PunchTime < to.Value.Date.AddDays(1));

        if (employeeId.HasValue)
            query = query.Where(a => a.EmployeeId == employeeId.Value);

        var logs = await query
            .OrderByDescending(a => a.PunchTime)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("ID,ZkUserId,Empleado,Fecha/Hora,Verificacion,Dispositivo");

        foreach (var log in logs)
        {
            var emp  = log.Employee?.Name ?? "-";
            var dev  = log.Device?.Name   ?? "-";
            sb.AppendLine($"{log.Id},{Csv(log.ZkUserId)},{Csv(emp)},{log.PunchTime:yyyy-MM-dd HH:mm:ss},{log.VerifyMode},{Csv(dev)}");
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        var fileName = $"asistencia_{DateTime.Now:yyyyMMdd_HHmm}.csv";
        return File(bytes, "text/csv", fileName);
    }

    private static string Csv(string? v) =>
        v is null ? "" : v.Contains(',') || v.Contains('"') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
}

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Infrastructure.Persistence;
using SenseFace.Services.Enrollment;

namespace SenseFace.Web.Controllers;

public sealed class EnrollmentController(AppDbContext db, EnrollmentService enrollmentSvc) : Controller
{
    // GET /Enrollment — lista de empleados con su estado de enrolamiento
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var employees = await db.Employees
            .Include(e => e.Biometrics)
            .Include(e => e.Devices).ThenInclude(ed => ed.Device)
            .OrderBy(e => e.Name)
            .ToListAsync(ct);

        var devices = await db.Devices
            .Where(d => d.IsActive)
            .OrderByDescending(d => d.IsEnrolmentMaster)
            .ThenBy(d => d.Name)
            .ToListAsync(ct);

        ViewBag.Devices = devices;
        ViewBag.MasterSerial = devices.FirstOrDefault(d => d.IsEnrolmentMaster)?.SerialNumber ?? devices.FirstOrDefault()?.SerialNumber ?? "";
        return View(employees);
    }

    // POST /Enrollment/Start — inicia enrolamiento para un empleado en un dispositivo
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(int employeeId, string deviceSerial, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
            return BadRequest(new { error = "Selecciona un dispositivo." });

        try
        {
            var req = await enrollmentSvc.CreateRequestAsync(employeeId, deviceSerial, ct);
            return Ok(new { requestId = req.Id, message = "Enrolamiento iniciado." });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    // GET /Enrollment/Status/{id} — estado actual del request (polling fallback)
    [HttpGet]
    public async Task<IActionResult> Status(int id, CancellationToken ct)
    {
        var req = await enrollmentSvc.GetStatusAsync(id, ct);
        if (req is null) return NotFound();

        return Json(new
        {
            requestId  = req.Id,
            status     = req.Status.ToString(),
            notes      = req.Notes,
            enrolledAt = req.EnrolledAt
        });
    }

    // POST /Enrollment/Cancel/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        await enrollmentSvc.CancelAsync(id, ct);
        return Ok(new { message = "Enrolamiento cancelado." });
    }

    // POST /Enrollment/DeleteUser/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUser(int id, CancellationToken ct)
    {
        try
        {
            await enrollmentSvc.DeleteUserAsync(id, ct);
            return Ok(new { message = "Usuario eliminado del dispositivo y de la base de datos." });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    // POST /Enrollment/RemoveFromDevice — quita al empleado de un solo dispositivo
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveFromDevice(int employeeId, int deviceId, CancellationToken ct)
    {
        try
        {
            await enrollmentSvc.RemoveFromDeviceAsync(employeeId, deviceId, ct);
            return Ok(new { message = "Empleado eliminado del dispositivo." });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    // POST /Enrollment/Share — compartir N empleados con un dispositivo destino
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Share(
        [FromForm] int[] EmployeeIds,
        [FromForm] string targetSerial,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(targetSerial))
            return BadRequest(new { error = "Selecciona un dispositivo destino." });
        if (EmployeeIds is null || EmployeeIds.Length == 0)
            return BadRequest(new { error = "Selecciona al menos un empleado." });

        try
        {
            var count = await enrollmentSvc.ReplicateEmployeesToDeviceAsync(EmployeeIds, targetSerial, ct);
            return Ok(new
            {
                message  = $"Compartidos {count} empleado(s) con {targetSerial}.",
                queued   = count
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    // GET /Enrollment/History — últimos enrolamientos completados
    [HttpGet]
    public async Task<IActionResult> History(CancellationToken ct)
    {
        var history = await db.EnrollmentRequests
            .Include(r => r.Employee)
            .OrderByDescending(r => r.RequestedAt)
            .Take(50)
            .Select(r => new
            {
                r.Id,
                r.EmployeeName,
                r.DeviceSerial,
                Status     = r.Status.ToString(),
                r.RequestedAt,
                r.EnrolledAt,
                r.Notes
            })
            .ToListAsync(ct);

        return Json(history);
    }
}

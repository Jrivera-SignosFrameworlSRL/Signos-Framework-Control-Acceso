using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Domain.Entities;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Web.Controllers;

public class DeviceConsoleController(AppDbContext db) : Controller
{
    // GET /DeviceConsole
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var devices = await db.Devices.Where(d => d.IsActive).ToListAsync(ct);
        ViewBag.Devices = devices;
        return View();
    }

    // GET /DeviceConsole/Queue — cola de comandos recientes (JSON)
    [HttpGet]
    public async Task<IActionResult> Queue(CancellationToken ct)
    {
        var raw = await db.DeviceCommandQueue
            .OrderByDescending(c => c.Id)
            .Take(50)
            .ToListAsync(ct);

        var rows = raw.Select(c => new
        {
            c.Id,
            c.CommandId,
            c.DeviceSerial,
            c.CommandType,
            payload   = c.Payload.Length > 120 ? c.Payload.Substring(0, 120) + "…" : c.Payload,
            status    = c.Status.ToString(),
            createdAt = c.CreatedAt.ToLocalTime().ToString("HH:mm:ss"),
            sentAt    = c.SentAt.HasValue ? c.SentAt.Value.ToLocalTime().ToString("HH:mm:ss") : null
        });
        return Json(rows);
    }

    // POST /DeviceConsole/Send — encola un comando manual
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(
        [FromForm] string deviceSerial,
        [FromForm] string commandType,
        [FromForm] string payload,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial) || string.IsNullOrWhiteSpace(payload))
            return BadRequest(new { error = "deviceSerial y payload son requeridos." });

        var nextId = await db.DeviceCommandQueue.AnyAsync(ct)
            ? await db.DeviceCommandQueue.MaxAsync(c => c.CommandId, ct) + 1
            : 1;

        // Si el usuario no escribió el prefijo C:{id}: lo añadimos automáticamente
        var finalPayload = payload.TrimStart().StartsWith("C:")
            ? payload
            : $"C:{nextId}:{payload}";

        db.DeviceCommandQueue.Add(new DeviceCommandQueue
        {
            CommandId    = nextId,
            DeviceSerial = deviceSerial,
            CommandType  = string.IsNullOrWhiteSpace(commandType) ? "MANUAL" : commandType,
            Payload      = finalPayload,
            Status       = CommandStatus.Pending,
            CreatedAt    = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);

        return Ok(new { commandId = nextId, payload = finalPayload });
    }

    // POST /DeviceConsole/ClearQueue — limpia comandos entregados/confirmados
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearQueue(CancellationToken ct)
    {
        await db.DeviceCommandQueue
            .Where(c => c.Status == CommandStatus.Acknowledged || c.Status == CommandStatus.Sent)
            .ExecuteDeleteAsync(ct);
        return Ok();
    }

    // POST /DeviceConsole/ClearPending — elimina comandos que aún no se han enviado al equipo.
    // Útil para descartar payloads obsoletos (ej. tras cambiar el formato de un comando).
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearPending(CancellationToken ct)
    {
        var deleted = await db.DeviceCommandQueue
            .Where(c => c.Status == CommandStatus.Pending)
            .ExecuteDeleteAsync(ct);
        return Ok(new { deleted });
    }
}

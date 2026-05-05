using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Domain.Entities;
using SenseFace.Infrastructure.Persistence;
using SenseFace.Web.Models;

namespace SenseFace.Web.Controllers;

public sealed class DeviceController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var devices = await db.Devices.OrderBy(d => d.Name).ToListAsync();
        return View(devices);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([FromForm] DeviceFormModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { error = "Datos inválidos." });

        if (await db.Devices.AnyAsync(d => d.IpAddress == form.IpAddress, ct))
            return BadRequest(new { error = $"Ya existe un dispositivo con IP {form.IpAddress}." });

        db.Devices.Add(new Device
        {
            Name         = form.Name,
            IpAddress    = form.IpAddress,
            Port         = form.Port,
            SerialNumber = form.SerialNumber,
            IsActive     = true
        });
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Dispositivo registrado." });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync(new object[] { id }, ct);
        if (device is null) return NotFound();
        device.IsActive = !device.IsActive;
        await db.SaveChangesAsync(ct);
        return Ok(new { active = device.IsActive });
    }

    // GET /Device/Get/{id} — devuelve los datos del dispositivo (para llenar el modal de editar)
    [HttpGet]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync(new object[] { id }, ct);
        if (device is null) return NotFound();
        return Json(new
        {
            device.Id,
            device.Name,
            device.IpAddress,
            device.Port,
            device.SerialNumber
        });
    }

    // POST /Device/Update/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, [FromForm] DeviceFormModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { error = "Datos inválidos." });

        var device = await db.Devices.FindAsync(new object[] { id }, ct);
        if (device is null) return NotFound(new { error = "Dispositivo no encontrado." });

        if (await db.Devices.AnyAsync(d => d.IpAddress == form.IpAddress && d.Id != id, ct))
            return BadRequest(new { error = $"Ya existe otro dispositivo con IP {form.IpAddress}." });

        device.Name         = form.Name;
        device.IpAddress    = form.IpAddress;
        device.Port         = form.Port;
        device.SerialNumber = form.SerialNumber;
        await db.SaveChangesAsync(ct);

        return Ok(new { message = "Dispositivo actualizado." });
    }

    // POST /Device/Delete/{id}
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync(new object[] { id }, ct);
        if (device is null) return NotFound(new { error = "Dispositivo no encontrado." });

        // Limpia comandos en cola del dispositivo
        await db.DeviceCommandQueue
            .Where(c => c.DeviceSerial == device.SerialNumber)
            .ExecuteDeleteAsync(ct);

        // Los AttendanceLogs quedan con DeviceId=null (DeleteBehavior.SetNull)
        db.Devices.Remove(device);
        await db.SaveChangesAsync(ct);

        return Ok(new { message = $"Dispositivo '{device.Name}' eliminado." });
    }

    // POST /Device/SetMaster — marca un dispositivo como maestro de enrolamiento (solo uno a la vez)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetMaster(int id, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync(new object[] { id }, ct);
        if (device is null) return NotFound();

        // Quita el flag de todos y lo pone solo en este
        await db.Devices.ExecuteUpdateAsync(s =>
            s.SetProperty(d => d.IsEnrolmentMaster, false), ct);

        device.IsEnrolmentMaster = true;
        await db.SaveChangesAsync(ct);
        return Ok(new { master = device.SerialNumber, name = device.Name });
    }
}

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
}

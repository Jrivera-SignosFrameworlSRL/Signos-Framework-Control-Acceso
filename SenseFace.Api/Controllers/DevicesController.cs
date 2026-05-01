using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Domain.DTOs;
using SenseFace.Domain.Entities;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Api.Controllers;

[ApiController]
[Route("api/devices")]
public sealed class DevicesController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct) =>
        Ok(await db.Devices
            .Select(d => new DeviceDto(d.Id, d.Name, d.IpAddress, d.Port, d.SerialNumber, d.IsActive))
            .ToListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDeviceRequest req, CancellationToken ct)
    {
        var device = new Device
        {
            Name         = req.Name,
            IpAddress    = req.IpAddress,
            Port         = req.Port,
            SerialNumber = req.SerialNumber
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(GetAll), new { id = device.Id },
            new DeviceDto(device.Id, device.Name, device.IpAddress, device.Port, device.SerialNumber, device.IsActive));
    }
}

using Microsoft.AspNetCore.Mvc;
using SenseFace.Domain.Interfaces;

namespace SenseFace.Host.Controllers;

[ApiController]
[Route("api/attendance")]
public sealed class AttendanceController(IAttendanceService svc) : ControllerBase
{
    [HttpGet("today")]
    public async Task<IActionResult> GetToday(CancellationToken ct) =>
        Ok(await svc.GetTodayAsync(ct));
}

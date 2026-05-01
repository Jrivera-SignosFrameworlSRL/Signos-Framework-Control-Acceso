using Microsoft.AspNetCore.Mvc;
using SenseFace.Domain.Interfaces;

namespace SenseFace.Api.Controllers;

[ApiController]
[Route("api/attendance")]
public sealed class AttendanceController(IAttendanceService attendanceService) : ControllerBase
{
    [HttpGet("today")]
    public async Task<IActionResult> GetToday(CancellationToken ct) =>
        Ok(await attendanceService.GetTodayAsync(ct));
}

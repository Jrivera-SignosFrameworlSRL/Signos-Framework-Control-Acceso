using Microsoft.AspNetCore.Mvc;

namespace SenseFace.Api.Controllers;

[ApiController]
[Route("api/biometric")]
public sealed class BiometricController : ControllerBase
{
    [HttpGet("status")]
    public IActionResult Status() => Ok(new { status = "online", utc = DateTime.UtcNow });
}

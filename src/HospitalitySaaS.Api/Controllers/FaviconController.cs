using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HospitalitySaaS.Api.Controllers;

[ApiController]
public class FaviconController : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("/favicon.ico")]
    public IActionResult Get() => NoContent();
}

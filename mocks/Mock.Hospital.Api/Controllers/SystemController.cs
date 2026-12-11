using Microsoft.AspNetCore.Mvc;

namespace Mock.Hospital.Api.Controllers;

// Service endpoints of the mock. They hold no patient data and need no MFSSIA access decision.
[ApiController]
public sealed class SystemController(SourceConfig config, AbsenceSigner signer) : ControllerBase
{
    // Whether the mock is up; setup/up.sh waits on it.
    [HttpGet("/health")]
    public IActionResult Health() => Ok(new { ok = true, source = config.SourceId });

    // The public test key of the source, for checking the signatures of absence statements.
    [HttpGet("/public-key")]
    public IActionResult PublicKey() => Ok(signer.PublicKey());
}

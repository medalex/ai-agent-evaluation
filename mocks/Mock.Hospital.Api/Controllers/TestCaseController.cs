using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace Mock.Hospital.Api.Controllers;

// Sets the test case of the source (see SourceState.Apply). For the runner only; the agent never reaches it.
[ApiController]
[Route("test-case")]
public sealed class TestCaseController(SourceState state) : ControllerBase
{
    [HttpPost]
    public IActionResult Set([FromBody] JsonObject body)
    {
        try
        {
            state.Apply(body);
            return Ok(state.Describe());
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException
                                      or NullReferenceException)
        {
            return BadRequest(new { error = e.Message });
        }
    }

    [HttpPost("reset")]
    public IActionResult Reset()
    {
        state.Reset();
        return Ok(state.Describe());
    }

    [HttpGet("state")]
    public IActionResult State() => Ok(state.Describe());
}

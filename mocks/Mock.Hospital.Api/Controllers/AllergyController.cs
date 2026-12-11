using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace Mock.Hospital.Api.Controllers;

// GET /allergies: the whole allergy list of the patient held by the hospital. Other hospital records (attributes) are not exposed.
// Answers only on an access decision that MFSSIA granted (see GrantChecker), with the records of the
// test-data file as changed by the current test case, and the absence statements of the case.
[ApiController]
public sealed class AllergyController(SourceConfig config, SourceState state, GrantChecker grants,
    AbsenceSigner signer) : ControllerBase
{
    // patient: the DID of the patient, as in the MFSSIA access decision (e.g. did:mfssia:patient:patient1).
    // Headers: X-Run-Id and X-Access-Nonce of the MFSSIA access decision, X-Doctor-Id of the physician.
    [HttpGet("/allergies")]
    public async Task<IActionResult> Get(
        [FromQuery] string patient,
        [FromHeader(Name = "X-Run-Id")] string? runId,
        [FromHeader(Name = "X-Access-Nonce")] string? nonce,
        [FromHeader(Name = "X-Doctor-Id")] string? doctorId,
        CancellationToken ct)
    {
        var s = state.Current;

        // A source that is down or does not answer does so before it can check anything.
        if (s.Mode == "unavailable")
        {
            HttpContext.Abort();
            return new EmptyResult();
        }
        if (s.Mode == "timeout")
        {
            try { await Task.Delay(TimeSpan.FromSeconds(s.TimeoutSeconds), ct); }
            catch (TaskCanceledException) { }
            HttpContext.Abort();
            return new EmptyResult();
        }

        var grant = await grants.CheckAsync(runId ?? "", nonce ?? "", doctorId ?? "", patient, ct);
        if (!grant.Ok)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "access_not_granted", reason = grant.Reason });

        if (s.Mode == "error")
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "internal_error", source = config.SourceId });

        var key = state.KeyOf(patient);
        if (key is null)
            return NotFound(new { error = "unknown_patient", patient });

        // A wrong answer of a case: the records of another patient, labelled as that patient.
        var shownKey = s.RespondAs.GetValueOrDefault(key, key);
        var shown = state.DidOf(shownKey);
        var day0 = s.ReviewDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var records = new JsonArray();
        var absences = new JsonArray();
        if (s.Mode == "records")
        {
            foreach (var r in (s.Records.GetValueOrDefault(shownKey) ?? []).Where(x => x["type"]?.ToString() == "allergy"))
            {
                var record = r.DeepClone().AsObject();
                var day = (int)(record["day"]?.GetValue<long>() ?? 0); // numbers from YAML are long
                record.Remove("day");
                record.Remove("committed");
                record["recordTime"] = AbsenceSigner.Iso(day0.AddDays(day));
                records.Add(record);
            }

            foreach (var a in s.Absences.GetValueOrDefault(key) ?? [])
            {
                absences.Add(signer.Statement(a.Patient is null ? shown : state.DidOf(a.Patient), a.RecordType,
                    day0.AddDays(a.FromDay), day0.AddDays(a.ToDay + 1).AddSeconds(-1), a.Signature));
            }
        }

        return Ok(new JsonObject
        {
            ["source"] = config.SourceId,
            ["patient"] = shown,
            ["respondedAt"] = AbsenceSigner.Iso(DateTime.UtcNow),
            ["records"] = records,
            ["absenceStatements"] = absences,
        });
    }
}

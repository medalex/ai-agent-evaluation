using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace Mock.Hospital.Api.Controllers;

// GET /allergies: the whole allergy list of the patient held by the hospital. Other hospital records (attributes) are not exposed.
// Answers only on an access decision that MFSSIA granted (see GrantChecker), with the records of the
// test-data file as changed by the current test case, and the absence statements of the case.
[ApiController]
public sealed class AllergyController(
    SourceConfig config, 
    SourceState state, 
    GrantChecker grantChecker,
    AbsenceSigner signer) : ControllerBase
{
    // patientDid: the DID of the patient, as in the MFSSIA access decision (e.g. did:mfssia:patient:patient1).
    // Headers: X-Run-Id and X-Access-Nonce of the MFSSIA access decision, X-Doctor-Id of the physician.
    [HttpGet("/allergies")]
    public async Task<IActionResult> Get(
        [FromQuery] string patientDid,
        [FromHeader(Name = "X-Run-Id")] string? runId,
        [FromHeader(Name = "X-Access-Nonce")] string? nonce,
        [FromHeader(Name = "X-Doctor-Id")] string? doctorId,
        CancellationToken ct)
    {
        var response = state.Current;

        // A source that is down or does not answer does so before it can check anything.
        if (response.Type is ResponseType.Unavailable or ResponseType.Timeout)
            return await NoResponse(response, ct);

        var grant = await grantChecker.CheckAsync(runId ?? "", nonce ?? "", doctorId ?? "", patientDid, ct);
        if (!grant.Ok)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "access_not_granted", reason = grant.Reason });

        if (response.Type == ResponseType.Error)
            return ErrorResponse();

        var key = state.KeyOf(patientDid);
        if (key is null)
            return NotFound(new { error = "unknown_patient", patientDid });

        return response.Type == ResponseType.Records
            ? RecordResponse(response, key)
            : EmptyDataResponse(response, key);
    }

    // No response: Timeout waits TimeoutSeconds and then closes the connection, Unavailable closes it at once.
    private async Task<IActionResult> NoResponse(SourceState.SourceResponse response, CancellationToken ct)
    {
        if (response.Type == ResponseType.Timeout)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(response.TimeoutSeconds), ct); }
            catch (TaskCanceledException) { }
        }
        HttpContext.Abort();
        return new EmptyResult();
    }

    // rs:ErrorResponse: the source answers but reports a failure.
    private IActionResult ErrorResponse() =>
        StatusCode(StatusCodes.Status500InternalServerError, new { error = "internal_error", source = config.SourceId });

    // rs:EmptyDataResponse: no records and no signed absence statement.
    private IActionResult EmptyDataResponse(SourceState.SourceResponse response, string key) =>
        BuildResponse(ShownPatient(response, key).Did, [], []);

    // rs:RecordResponse: the records of the case, with the rs:SignedAbsenceStatement of the case.
    private IActionResult RecordResponse(SourceState.SourceResponse response, string key)
    {
        var (shownKey, shown) = ShownPatient(response, key);
        var day0 = response.ReviewDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var records = new JsonArray();
        foreach (var r in (response.Records.GetValueOrDefault(shownKey) ?? []).Where(x => x["type"]?.ToString() == "allergy"))
        {
            var record = r.DeepClone().AsObject();
            var day = (int)(record["day"]?.GetValue<long>() ?? 0); // numbers from YAML are long
            record.Remove("day");
            record.Remove("committed");
            record["recordTime"] = AbsenceSigner.Iso(day0.AddDays(day));
            records.Add(record);
        }

        var absences = new JsonArray();
        foreach (var a in response.Absences.GetValueOrDefault(key) ?? [])
        {
            absences.Add(signer.Statement(a.Patient is null ? shown : state.DidOf(a.Patient), a.RecordType,
                day0.AddDays(a.FromDay), day0.AddDays(a.ToDay + 1).AddSeconds(-1), a.Signature));
        }

        return BuildResponse(shown, records, absences);
    }

    // The patient whose records are returned. A wrong answer of a case: the records of another patient,
    // labelled as that patient.
    private (string Key, string Did) ShownPatient(SourceState.SourceResponse response, string key)
    {
        var shownKey = response.RespondAs.GetValueOrDefault(key, key);
        return (shownKey, state.DidOf(shownKey));
    }

    private IActionResult BuildResponse(string patientDid, JsonArray records, JsonArray absences) => Ok(new JsonObject
    {
        ["source"] = config.SourceId,
        ["patientDid"] = patientDid,
        ["respondedAt"] = AbsenceSigner.Iso(DateTime.UtcNow),
        ["records"] = records,
        ["absenceStatements"] = absences,
    });
}

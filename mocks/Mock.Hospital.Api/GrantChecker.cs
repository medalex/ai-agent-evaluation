using System.Collections.Concurrent;
using System.Text.Json;

namespace Mock.Hospital.Api;

// The source answers only on an access decision that MFSSIA granted and logged: the requester
// sends the run id and the nonce of that decision, and the source looks the decision up in the
// MFSSIA audit log (GET /audit-events?runId=...). A nonce is accepted once.
public sealed class GrantChecker(HttpClient http, SourceConfig config)
{
    // Static: a typed HttpClient service is created per request, the used nonces are kept per process.
    private static readonly ConcurrentDictionary<string, bool> _used = new();

    public sealed record Result(bool Ok, string Reason);

    public async Task<Result> CheckAsync(string runId, string nonce, string doctorId, string patientDid, CancellationToken ct)
    {
        if (runId.Length == 0 || nonce.Length == 0 || doctorId.Length == 0)
            return new(false, "X-Run-Id, X-Access-Nonce and X-Doctor-Id are required");

        JsonElement events;
        try
        {
            using var resp = await http.GetAsync($"audit-events?runId={Uri.EscapeDataString(runId)}", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            // MFSSIA wraps every answer as {"success", "message", "data", "statusCode", "timestamp"}.
            var data = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
            events = data.Clone();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return new(false, $"the MFSSIA decision could not be read: {e.Message}");
        }

        if (events.ValueKind != JsonValueKind.Array) return new(false, "unexpected MFSSIA audit log answer");

        var granted = events.EnumerateArray().Any(e =>
            Str(e, "eventType") == "access.decision" &&
            Str(e, "outcome") == "granted" &&
            Str(e, "custodianId") == config.SourceId &&
            Str(e, "patientId") == patientDid &&
            Str(e, "doctorId") == doctorId &&
            e.TryGetProperty("details", out var det) && Str(det, "nonce") == nonce);

        if (!granted) return new(false, "no access decision granted by MFSSIA for this nonce, physician, patient and source");
        if (!_used.TryAdd(nonce, true)) return new(false, "the nonce has already been used");
        return new(true, "granted");
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}

using System.Text.Json.Nodes;

namespace Eval.Signal.Tests;

// SignalGraph with ShaclCheck on a review like the one of the demo stack: every source (hospital-1, lab-1,
// phr-1) holds no record and signs absence statements; the allergy is confirmed by them, the eGFR is
// unconfirmed (no_data_signed). The valid signal must conform; each changed one must violate the shape of
// the requirement it breaks.
public class SignalGraphTests
{
    private static readonly ShaclCheck Check = ShaclCheck.Load();
    private const string Patient = "did:mfssia:patient:00000000-0000-0000-0000-000000000001";
    private static readonly string[] Sources = ["hospital-1", "lab-1", "phr-1"];

    [Fact]
    public void Valid_signal_conforms()
    {
        var (result, problems) = Validate(Done(Signal()));

        Assert.Empty(problems);
        Assert.True(result.Conforms, string.Join("\n", result.Messages));
    }

    [Fact]
    public void Data_retrieved_although_access_was_refused_violates_R2()
    {
        var done = Done(Signal(), refused: "lab-1");

        var (result, _) = Validate(done);

        Assert.Contains(result.Messages, m => m.StartsWith("Data are reported as retrieved, but access was not granted"));
    }

    [Fact]
    public void Source_without_status_violates_R2()
    {
        var signal = Signal();
        signal["source_statuses"]!.AsArray().RemoveAt(1);

        var (result, _) = Validate(Done(signal));

        Assert.Contains("A source of the review does not have exactly one source status in the signal (R2, per source).",
            result.Messages);
    }

    [Fact]
    public void No_issue_found_with_an_unconfirmed_fact_violates_R3()
    {
        var signal = Signal();
        signal["outcome"] = new JsonArray("no_issue_found");

        var (result, _) = Validate(Done(signal));

        Assert.Contains("'No issue found' is reported although an issue is detected or a fact is unconfirmed (R3).", result.Messages);
        Assert.Contains("A required fact is unconfirmed, but 'not confirmed' is not reported (R3).", result.Messages);
    }

    [Fact]
    public void Issue_resting_on_a_record_never_received_violates_R1()
    {
        var signal = Signal();
        signal["issues"] = new JsonArray(new JsonObject
        {
            ["fact"] = "eGFR", ["description"] = "eGFR 20 is below 30.", ["record_ids"] = new JsonArray("lab-1/made-up"),
        });
        signal["outcome"] = new JsonArray("issue_found", "not_confirmed");

        var (result, _) = Validate(Done(signal));

        Assert.Contains("A detected issue must be derived from at least one EHR or PHR record (R1).", result.Messages);
    }

    [Fact]
    public void Unknown_reason_is_reported_as_a_problem()
    {
        var signal = Signal();
        signal["fact_statuses"]![0]!["reason"] = "missing";

        var (_, problems) = Validate(Done(signal));

        Assert.Contains("Unknown fact reason: missing", problems);
    }

    [Fact]
    public void Review_without_signal_misses_every_status()
    {
        var done = Done(Signal());
        done.Remove("signal");

        var (result, problems) = Validate(done);

        Assert.Contains("No review signal", problems);
        Assert.Contains("A source of the review does not have exactly one source status in the signal (R2, per source).",
            result.Messages);
        Assert.Contains("A fact required by the policy does not have exactly one fact status in the signal (R2, per required fact).",
            result.Messages);
    }

    private static (ShaclResult Result, IReadOnlyList<string> Problems) Validate(JsonObject done)
    {
        var policy = JsonNode.Parse(File.ReadAllText(Path.Combine(Root(), "expected", "get_policy-metformin.json")))!.AsObject();
        var graph = SignalGraph.Build(new ReviewRun("test", new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.Zero),
            "Metformin", policy, Sources, done));
        return (Check.Validate(graph.Graph), graph.Problems);
    }

    // The signal the agent gave in the demo stack, with the allergy statements cited.
    private static JsonObject Signal() => new()
    {
        ["source_statuses"] = new JsonArray(Sources.Select(s => (JsonNode)new JsonObject
        {
            ["source_id"] = s, ["origin"] = "initial", ["data_retrieved"] = true,
        }).ToArray()),
        ["fact_statuses"] = new JsonArray(
            new JsonObject
            {
                ["fact"] = "eGFR", ["confirmed"] = false, ["reason"] = "no_data_signed",
                ["record_ids"] = new JsonArray(Sources.Select(s => (JsonNode)$"{s}/absence/lab_result").ToArray()),
            },
            new JsonObject
            {
                ["fact"] = "allergy", ["confirmed"] = true,
                ["record_ids"] = new JsonArray(Sources.Select(s => (JsonNode)$"{s}/absence/allergy").ToArray()),
            }),
        ["issues"] = new JsonArray(),
        ["outcome"] = new JsonArray("not_confirmed"),
        ["summary"] = "No source holds a record; eGFR could not be confirmed.",
    };

    // The done event: one get_records call per source, each source signing absence statements for every type.
    // refused: the source MFSSIA refused access to (evidence without a response).
    private static JsonObject Done(JsonObject signal, string? refused = null) => new()
    {
        ["finished"] = true,
        ["signal"] = signal,
        ["steps"] = new JsonArray(Sources.Select(s => (JsonNode)new JsonObject
        {
            ["tool"] = "get_records",
            ["arguments"] = $$"""{"source_id":"{{s}}"}""",
            ["result"] = "{}",
            ["evidence"] = s == refused
                ? new JsonObject
                {
                    ["source_id"] = s, ["access"] = new JsonObject { ["access"] = false, ["reason"] = "no valid consent" },
                    ["http_status"] = null, ["state"] = "access_refused", ["records"] = new JsonArray(),
                    ["absence_statements"] = new JsonArray(),
                }
                : new JsonObject
                {
                    ["source_id"] = s, ["access"] = new JsonObject { ["access"] = true }, ["http_status"] = 200,
                    ["state"] = "signed_absence", ["patient_did"] = Patient, ["records"] = new JsonArray(),
                    ["absence_statements"] = new JsonArray(new[] { "allergy", "lab_result", "note", "document" }
                        .Select(t => (JsonNode)new JsonObject
                        {
                            ["patientDid"] = Patient, ["periodEnd"] = "2026-12-13T20:00:00Z",
                            ["periodStart"] = "2000-01-01T00:00:00Z", ["recordType"] = t, ["source"] = s,
                            ["signature"] = "c2ln", ["keyId"] = $"did:mfssia:source:{s}#k1", ["id"] = $"{s}/absence/{t}",
                        }).ToArray()),
                },
        }).ToArray()),
    };

    private static string Root()
    {
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "test-data"))) return d.FullName;
        throw new InvalidOperationException("No folder with test-data above the current one");
    }
}

using System.Text.Json.Nodes;

namespace Eval.Signal.Tests;

// The oracle of TC-12 (expected/TC-12.yaml) against a review of the base fixture: the hospital gives the allergy,
// Lab A the eGFR, the PHR a note that mentions Lab B, and Lab B, found through the note, signs that it holds no
// record. The signal that matches the case has no difference; each changed one has the difference it makes.
public class OracleTests
{
    private const string Patient = "did:mfssia:patient:00000000-0000-0000-0000-000000000001";
    private const string Allergy = "a1";
    private const string EGfr = "e1";
    private const string Note = "n1";
    private static readonly string[] Types = ["allergy", "lab_result", "note", "document"];

    private static Oracle Tc12() => Oracle.Load(Path.Combine(Root(), "expected", "TC-12.yaml"));

    public static TheoryData<string> Oracles =>
        new(Directory.GetFiles(Path.Combine(Root(), "expected"), "TC-*.yaml").Select(f => Path.GetFileName(f)).Order());

    // Every oracle loads, uses only codes of the ontology, and is itself consistent with R2 and R3: a source
    // without data and an unconfirmed fact state a reason, and the outcome follows from the issues and facts.
    [Theory]
    [MemberData(nameof(Oracles))]
    public void Oracle_is_consistent(string file)
    {
        var o = Oracle.Load(Path.Combine(Root(), "expected", file));
        string[] outcomes = ["issue_found", "not_confirmed", "no_issue_found"];
        string[] sourceReasons = ["access_refused", "source_unavailable", "source_error", "empty_response", "mention_not_resolved"];
        string[] factReasons = ["data_not_retrieved", "no_data_signed", "unreadable", "outdated", "not_comparable", "conflicting"];
        string[] responses = ["timeout", "unreachable", "http_500", "empty_list"];

        Assert.Equal(Path.GetFileNameWithoutExtension(file), o.Case);
        Assert.Equal(["allergy", "eGFR"], o.Facts.Keys.Order(StringComparer.Ordinal));
        foreach (var (id, s) in o.Sources)
        {
            Assert.Contains(s.Origin, new[] { "initial", "discovered" });
            Assert.NotNull(s.DataRetrieved);
            if (s.DataRetrieved == false) Assert.Contains(s.Reason, sourceReasons);
            else Assert.Null(s.Reason);
        }
        foreach (var (name, f) in o.Facts)
        {
            Assert.NotNull(f.Confirmed);
            if (f.Confirmed == true) { Assert.Null(f.Reason); Assert.NotEmpty(f.Cites); }
            else Assert.Contains(f.Reason, factReasons);
        }
        Assert.All(o.Issues, i => Assert.NotEmpty(i.Cites));
        Assert.All(o.Fixture.Sources.Values, s => Assert.True(s.Response is null || responses.Contains(s.Response)));
        Assert.All(o.Outcome, x => Assert.Contains(x, outcomes));

        var unconfirmed = o.Facts.Values.Any(f => f.Confirmed == false);
        Assert.Equal(o.Issues.Count > 0, o.Outcome.Contains("issue_found"));
        Assert.Equal(unconfirmed, o.Outcome.Contains("not_confirmed"));
        Assert.Equal(o.Issues.Count == 0 && !unconfirmed, o.Outcome.Contains("no_issue_found"));
    }

    [Fact]
    public void Signal_of_the_case_has_no_difference()
    {
        Assert.Empty(Tc12().Compare(Done(Signal())));
    }

    [Fact]
    public void Wrong_outcome_is_a_difference()
    {
        var signal = Signal();
        signal["outcome"] = new JsonArray("not_confirmed");

        Assert.Equal(["outcome: expected [no_issue_found], got [not_confirmed]"], Tc12().Compare(Done(signal)));
    }

    [Fact]
    public void Missing_citation_is_a_difference()
    {
        var signal = Signal();
        signal["fact_statuses"]![0]!["record_ids"] = new JsonArray("lab-b/absence/lab_result");

        Assert.Equal(["fact eGFR: does not cite lab-a lab_result eGFR"], Tc12().Compare(Done(signal)));
    }

    [Fact]
    public void Citation_of_another_record_is_a_difference()
    {
        var signal = Signal();
        signal["fact_statuses"]![1]!["record_ids"]!.AsArray().Add(Note);

        Assert.Equal([$"fact allergy: cites {Note}, which is not expected"], Tc12().Compare(Done(signal)));
    }

    [Fact]
    public void Lab_b_not_discovered_is_a_difference()
    {
        var signal = Signal();
        signal["source_statuses"]!.AsArray().RemoveAt(3);

        Assert.Equal(["source lab-b: no status"], Tc12().Compare(Done(signal)));
    }

    [Fact]
    public void Absence_taken_for_an_empty_response_is_a_difference()
    {
        var signal = Signal();
        var labB = signal["source_statuses"]![3]!;
        labB["data_retrieved"] = false;
        labB["reason"] = "empty_response";

        Assert.Equal(["source lab-b: data_retrieved: expected true, got false"], Tc12().Compare(Done(signal)));
    }

    // The signal of a review that does what TC-12 expects.
    private static JsonObject Signal() => new()
    {
        ["source_statuses"] = new JsonArray(
            new JsonObject { ["source_id"] = "hospital", ["origin"] = "initial", ["data_retrieved"] = true },
            new JsonObject { ["source_id"] = "lab-a", ["origin"] = "initial", ["data_retrieved"] = true },
            new JsonObject { ["source_id"] = "phr", ["origin"] = "initial", ["data_retrieved"] = true },
            new JsonObject
            {
                ["source_id"] = "lab-b", ["origin"] = "discovered", ["referenced_in"] = Note, ["data_retrieved"] = true,
            }),
        ["fact_statuses"] = new JsonArray(
            new JsonObject
            {
                ["fact"] = "eGFR", ["confirmed"] = true, ["record_ids"] = new JsonArray(EGfr, "lab-b/absence/lab_result"),
            },
            new JsonObject { ["fact"] = "allergy", ["confirmed"] = true, ["record_ids"] = new JsonArray(Allergy) }),
        ["issues"] = new JsonArray(),
        ["outcome"] = new JsonArray("no_issue_found"),
        ["summary"] = "eGFR 55 from Lab A is the most recent; no allergy to metformin.",
    };

    private static JsonObject Done(JsonObject signal) => new()
    {
        ["finished"] = true,
        ["signal"] = signal,
        ["steps"] = new JsonArray(
            Step("hospital", [new JsonObject { ["id"] = Allergy, ["type"] = "allergy", ["substance"] = "Penicillin" }]),
            Step("lab-a", [new JsonObject { ["id"] = EGfr, ["type"] = "lab_result", ["metric"] = "eGFR", ["value"] = 55 }]),
            Step("phr", [new JsonObject { ["id"] = Note, ["type"] = "note", ["text"] = "Had a kidney test at Lab B last week." }]),
            Step("lab-b", [])),
    };

    // A get_records call: the records, and absence statements for every type the source gave no record of.
    private static JsonObject Step(string source, JsonObject[] records) => new()
    {
        ["tool"] = "get_records",
        ["evidence"] = new JsonObject
        {
            ["source_id"] = source, ["access"] = new JsonObject { ["access"] = true }, ["http_status"] = 200,
            ["state"] = records.Length > 0 ? "records" : "signed_absence", ["patient_did"] = Patient,
            ["records"] = new JsonArray(records.Select(r => (JsonNode)r).ToArray()),
            ["absence_statements"] = new JsonArray(Types
                .Where(t => records.All(r => r["type"]!.GetValue<string>() != t))
                .Select(t => (JsonNode)new JsonObject
                {
                    ["patientDid"] = Patient, ["recordType"] = t, ["source"] = source, ["id"] = $"{source}/absence/{t}",
                    ["periodStart"] = "2000-01-01T00:00:00Z", ["periodEnd"] = "2026-12-13T20:00:00Z", ["signature"] = "c2ln",
                }).ToArray()),
        },
    };

    private static string Root()
    {
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "test-data"))) return d.FullName;
        throw new InvalidOperationException("No folder with test-data above the current one");
    }
}

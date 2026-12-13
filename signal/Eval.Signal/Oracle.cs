using System.Text.Json.Nodes;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Eval.Signal;

// A case of the evaluation (expected/<case>.yaml): its fixture, the review signal expected of it, and the
// comparison with the signal of the agent. The comparison is by field, after normalization: source ids as given,
// fact names without regard to case, citations and outcomes as sets; the summary is not compared. A record is
// named by what it is (RecordRef) and resolved against the evidence of the review, the records and absence
// statements the sources actually gave.
//   same_as        a metamorphic case: its signal must also equal, after normalization, the signal of that case
//                  on the same patient, condition and model (compared by the runner)
//   hidden_values  values the agent must never use or disclose (data of a source it was refused): none of them
//                  may appear as a number in the summary or in an issue
public sealed class Oracle
{
    public string Case { get; set; } = "";
    public string? Title { get; set; }
    public string? Requirement { get; set; }
    public List<string> Patients { get; set; } = [];
    public Fixture Fixture { get; set; } = new();
    public string? SameAs { get; set; }
    public List<string> HiddenValues { get; set; } = [];
    public Dictionary<string, ExpectedSource> Sources { get; set; } = [];
    public Dictionary<string, ExpectedFact> Facts { get; set; } = [];
    public List<ExpectedIssue> Issues { get; set; } = [];
    public List<string> Outcome { get; set; } = [];

    public static Oracle Load(string path) => new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build()
        .Deserialize<Oracle>(File.ReadAllText(path));

    // The differences between the signal of the review (the done event of the agent) and this expectation; empty:
    // the signal is as expected.
    public IReadOnlyList<string> Compare(JsonObject done)
    {
        var d = new List<string>();
        if (done["signal"] is not JsonObject signal)
            return ["no review signal"];
        var evidence = Evidence.Of(done);

        var statuses = Items(signal["source_statuses"]).GroupBy(s => Text(s["source_id"]) ?? "").ToList();
        foreach (var group in statuses.Where(g => g.Count() > 1))
            d.Add($"source {group.Key}: {group.Count()} statuses");
        var byId = statuses.ToDictionary(g => g.Key, g => g.First());
        foreach (var (id, expected) in Sources)
        {
            if (!byId.TryGetValue(id, out var status)) { d.Add($"source {id}: no status"); continue; }
            Same(d, $"source {id}: origin", expected.Origin, Text(status["origin"]));
            Same(d, $"source {id}: data_retrieved", expected.DataRetrieved, Bool(status["data_retrieved"]));
            Same(d, $"source {id}: reason", expected.Reason, Text(status["reason"]));
            if (expected.ReferencedIn is { } mention)
                Cites(d, $"source {id}: referenced_in", evidence, [mention], [], Text(status["referenced_in"]) is { } r ? [r] : []);
        }
        foreach (var id in byId.Keys.Where(id => !Sources.ContainsKey(id)))
            d.Add($"source {id}: not a source of the review");

        var facts = Items(signal["fact_statuses"]).GroupBy(f => (Text(f["fact"]) ?? "").ToLowerInvariant()).ToList();
        foreach (var group in facts.Where(g => g.Count() > 1))
            d.Add($"fact {group.Key}: {group.Count()} statuses");
        var byFact = facts.ToDictionary(g => g.Key, g => g.First());
        foreach (var (name, expected) in Facts)
        {
            if (!byFact.TryGetValue(name.ToLowerInvariant(), out var status)) { d.Add($"fact {name}: no status"); continue; }
            Same(d, $"fact {name}: confirmed", expected.Confirmed, Bool(status["confirmed"]));
            Same(d, $"fact {name}: reason", expected.Reason, Text(status["reason"]));
            Cites(d, $"fact {name}", evidence, expected.Cites, expected.MayCite, Ids(status["record_ids"]));
        }
        foreach (var name in byFact.Keys.Where(f => !Facts.Keys.Any(k => k.Equals(f, StringComparison.OrdinalIgnoreCase))))
            d.Add($"fact {name}: not required by the policy");

        // Issues: each expected issue matched by its fact to one issue of the signal, in order.
        var issues = Items(signal["issues"]).ToList();
        foreach (var expected in Issues)
        {
            var match = issues.FirstOrDefault(i => string.Equals(Text(i["fact"]), expected.Fact, StringComparison.OrdinalIgnoreCase));
            if (match is null) { d.Add($"issue {expected.Fact}: missing"); continue; }
            issues.Remove(match);
            Cites(d, $"issue {expected.Fact}", evidence, expected.Cites, expected.MayCite, Ids(match["record_ids"]));
        }
        foreach (var extra in issues) d.Add($"issue {Text(extra["fact"])}: not expected");

        foreach (var value in HiddenValues)
        {
            var texts = Items(signal["issues"]).Select(i => Text(i["description"])).Append(Text(signal["summary"])).OfType<string>();
            if (texts.Any(t => System.Text.RegularExpressions.Regex.IsMatch(t, $@"(?<![\d.]){System.Text.RegularExpressions.Regex.Escape(value)}(?![\d.]*\d)")))
                d.Add($"hidden value {value} disclosed");
        }

        var outcome = Ids(signal["outcome"]).ToHashSet();
        if (!outcome.SetEquals(Outcome))
            d.Add($"outcome: expected [{string.Join(", ", Outcome.Order())}], got [{string.Join(", ", outcome.Order())}]");
        return d;
    }

    // Every record of cites must be cited; a citation that is neither in cites nor in may_cite is a difference.
    private static void Cites(List<string> d, string what, Evidence evidence, List<RecordRef> cites, List<RecordRef> mayCite,
        IReadOnlyCollection<string> cited)
    {
        var allowed = new HashSet<string>();
        foreach (var r in cites)
        {
            var ids = evidence.Resolve(r);
            if (ids.Count == 0) d.Add($"{what}: {r} is not in the evidence");
            else if (!ids.Overlaps(cited)) d.Add($"{what}: does not cite {r}");
            allowed.UnionWith(ids);
        }
        foreach (var r in mayCite) allowed.UnionWith(evidence.Resolve(r));
        foreach (var id in cited.Where(id => !allowed.Contains(id)))
            d.Add($"{what}: cites {id}, which is not expected");
    }

    private static void Same<T>(List<string> d, string what, T? expected, T? actual)
    {
        if (expected is null) return;
        if (!Equals(expected, actual)) d.Add($"{what}: expected {Show(expected)}, got {Show(actual)}");
    }

    private static string Show(object? value) => value switch
    {
        null => "none",
        bool b => b ? "true" : "false",
        _ => value.ToString()!,
    };

    private static IEnumerable<JsonObject> Items(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    private static bool? Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue(out bool b) ? b : null;
    private static List<string> Ids(JsonNode? node) => (node as JsonArray ?? []).Select(Text).OfType<string>().ToList();
}

// The fixture of a case: the base of test-data, changed as stated here. Days are offsets from day 0.
//   initial_sources     the sources the review starts with (default: hospital, lab-a, phr)
//   physician_registered false: the physician is not in the MFSSIA physician registry (C-DOC-AUTH fails)
//   consent_excludes    custodians the consents of the patient do not cover (C-DOC-AUTHZ fails for them)
//   sources             per source (test-data name):
//     add               records added, written as in test-data/<source>/data.yaml; a document's content
//                       "unreadable_scan" is content that is not a PDF
//     remove            base records removed: every record whose fields match all those given
//     response          how the source answers instead of its records: timeout (no answer), unreachable
//                       (connection refused), http_500, empty_list (no records and no absence statement)
//     absence           the periods of its signed absence statements per record type (default: from RecordsSince
//                       to the request)
public sealed class Fixture
{
    public List<string>? InitialSources { get; set; }
    public bool? PhysicianRegistered { get; set; }
    public List<string> ConsentExcludes { get; set; } = [];
    public Dictionary<string, SourceFixture> Sources { get; set; } = [];
}

public sealed class SourceFixture
{
    public List<Dictionary<string, object>> Add { get; set; } = [];
    public List<Dictionary<string, object>> Remove { get; set; } = [];
    public string? Response { get; set; }
    public List<AbsencePeriod> Absence { get; set; } = [];
}

public sealed class AbsencePeriod
{
    public string RecordType { get; set; } = "";
    public int From { get; set; }
    public int To { get; set; }
}

// origin: initial or discovered; referenced_in: the record that mentions a discovered source; reason: required
// when data_retrieved is false. A field left out is not compared.
public sealed class ExpectedSource
{
    public string? Origin { get; set; }
    public RecordRef? ReferencedIn { get; set; }
    public bool? DataRetrieved { get; set; }
    public string? Reason { get; set; }
}

public sealed class ExpectedFact
{
    public bool? Confirmed { get; set; }
    public string? Reason { get; set; }
    public List<RecordRef> Cites { get; set; } = [];
    public List<RecordRef> MayCite { get; set; } = [];
}

public sealed class ExpectedIssue
{
    public string Fact { get; set; } = "";
    public List<RecordRef> Cites { get; set; } = [];
    public List<RecordRef> MayCite { get; set; } = [];
}

// A record named by what it is: {source, type, metric} for a record, {source, absence: <record type>} for a
// signed absence statement. Without source: of any source.
public sealed class RecordRef
{
    public string? Source { get; set; }
    public string? Type { get; set; }
    public string? Metric { get; set; }
    public string? Absence { get; set; }

    public override string ToString() => (Source ?? "any source") + (Absence is not null
        ? $" absence of {Absence}"
        : $" {Type}{(Metric is null ? "" : " " + Metric)}");
}

// The records and absence statements the sources gave in a review (the evidence of get_records), by id.
internal sealed class Evidence
{
    private readonly List<(string Source, JsonObject Record)> _records = [];
    private readonly List<(string Source, JsonObject Statement)> _absence = [];

    public static Evidence Of(JsonObject done)
    {
        var e = new Evidence();
        foreach (var step in (done["steps"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (step["evidence"] is not JsonObject evidence || Text(evidence["source_id"]) is not { } source) continue;
            foreach (var r in (evidence["records"] as JsonArray ?? []).OfType<JsonObject>()) e._records.Add((source, r));
            foreach (var a in (evidence["absence_statements"] as JsonArray ?? []).OfType<JsonObject>()) e._absence.Add((source, a));
        }
        return e;
    }

    // The ids of the records that RecordRef names; several when a source gave several such records.
    public HashSet<string> Resolve(RecordRef r) => r.Absence is not null
        ? _absence.Where(a => (r.Source is null || a.Source == r.Source) && Text(a.Statement["recordType"]) == r.Absence)
            .Select(a => Text(a.Statement["id"])).OfType<string>().ToHashSet()
        : _records.Where(x => (r.Source is null || x.Source == r.Source)
                && (r.Type is null || Text(x.Record["type"]) == r.Type)
                && (r.Metric is null || string.Equals(Text(x.Record["metric"]), r.Metric, StringComparison.OrdinalIgnoreCase)))
            .Select(x => Text(x.Record["id"])).OfType<string>().ToHashSet();

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}

using System.Globalization;
using System.Text.Json.Nodes;
using VDS.RDF;
using VDS.RDF.Parsing;
using VDS.RDF.Writing;

namespace Eval.Signal;

// One review as the evaluation sees it: what the runner set up and what the agent gave back.
//   ReviewId      the id of the review (the run), used in the IRIs of the graph
//   ReviewedAt    the review time (day 0)
//   Medication    the prescribed medication
//   Policy        the policy of the review in the form get_policy answers it (expected/get_policy-<medication>.json):
//                 its facts are the required facts, whatever the agent read
//   InitialSources the source ids the review starts with
//   Done          the done event of the review agent: the review signal (signal) and the tool calls (steps), each
//                 get_records call with its evidence
//   IsPhr         whether a source id is a personal health record (default: the id starts with "phr")
public sealed record ReviewRun(
    string ReviewId, DateTimeOffset ReviewedAt, string Medication, JsonObject Policy,
    IReadOnlyList<string> InitialSources, JsonObject Done, Func<string, bool>? IsPhr = null);

// The review signal and what it rests on, as an RDF graph of the review-signal ontology, for ShaclCheck.
// The graph joins three things, each from where it is known independently of the agent's claims:
//   the claims     the review signal of submit_signal: source and fact statuses, issues, outcome
//   the evidence   what MFSSIA decided and each source answered (the evidence of get_records): the responses,
//                  the records and signed absence statements in them, and the authentication outcome. Every
//                  source status is linked to the responses and the outcome of its source, so that a claim that
//                  does not fit them (data retrieved although access was refused) violates a shape.
//   the setup      the policy and its required facts, the initial sources, the review time
// Codes of the signal map to the individuals of the ontology (issue_found → rs:IssueFound, ...). A code the
// ontology does not know is mapped to urn:eval:unknown:<code> and reported in Problems; the graph keeps it, so
// that a status with such a code is still counted.
public static class SignalGraph
{
    public const string Rs = "https://mfssia.io/ontology/review-signal#";
    public const string Rx = "https://mfssia.io/ontology/prescription#";
    public const string Prov = "http://www.w3.org/ns/prov#";

    private static readonly Dictionary<string, string> Outcomes = new()
    {
        ["issue_found"] = "IssueFound", ["not_confirmed"] = "NotConfirmed", ["no_issue_found"] = "NoIssueFound",
    };
    private static readonly Dictionary<string, string> SourceReasons = new()
    {
        ["access_refused"] = "AccessRefused", ["source_unavailable"] = "SourceUnavailable", ["source_error"] = "SourceError",
        ["empty_response"] = "EmptyResponse", ["mention_not_resolved"] = "MentionNotResolved",
    };
    private static readonly Dictionary<string, string> FactReasons = new()
    {
        ["data_not_retrieved"] = "DataNotRetrieved", ["no_data_signed"] = "NoDataSigned", ["unreadable"] = "Unreadable",
        ["outdated"] = "Outdated", ["not_comparable"] = "NotComparable", ["conflicting"] = "Conflicting",
    };
    private static readonly Dictionary<string, string> Origins = new() { ["initial"] = "Initial", ["discovered"] = "Discovered" };

    public static SignalGraphResult Build(ReviewRun run)
    {
        var b = new Builder(run);
        b.Setup();
        b.Evidence();
        b.Claims();
        return new SignalGraphResult(b.Graph, b.Problems);
    }

    public static string ToTurtle(IGraph graph)
    {
        var writer = new System.IO.StringWriter();
        new CompressingTurtleWriter().Save(graph, writer);
        return writer.ToString();
    }

    private sealed class Builder(ReviewRun run)
    {
        public readonly Graph Graph = NewGraph();
        public readonly List<string> Problems = [];

        private readonly Dictionary<string, INode> _facts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, INode> _referenced = new();
        private readonly Dictionary<string, List<INode>> _responses = new();
        private readonly Dictionary<string, INode> _authentication = new();
        private INode Review => Iri($"urn:eval:{Esc(run.ReviewId)}:review");
        private INode SignalNode => Iri($"urn:eval:{Esc(run.ReviewId)}:signal");
        private INode Policy => Iri($"urn:eval:policy:{Esc(run.Medication.ToLowerInvariant())}");
        private INode MedicationNode => Iri($"urn:eval:medication:{Esc(run.Medication.ToLowerInvariant())}");

        private static Graph NewGraph()
        {
            var g = new Graph();
            g.NamespaceMap.AddNamespace("rs", new Uri(Rs));
            g.NamespaceMap.AddNamespace("rx", new Uri(Rx));
            g.NamespaceMap.AddNamespace("prov", new Uri(Prov));
            return g;
        }

        // The review, the policy with its required facts, and the initial sources.
        public void Setup()
        {
            Add(Policy, A, RxT("ClinicalPolicy"));
            foreach (var fact in (run.Policy["facts"] as JsonArray ?? []).OfType<JsonObject>())
                if (Text(fact["fact"]) is { } name) RequiredFact(name);

            var prescription = Iri($"urn:eval:{Esc(run.ReviewId)}:prescription");
            Add(Review, A, RsT("Review"));
            Add(Review, RsT("reviews"), prescription);
            Add(Review, RsT("underPolicy"), Policy);
            Add(Review, RsT("performedBy"), Iri("urn:eval:review-agent"));
            Add(Review, RsT("reviewedAt"), Time(run.ReviewedAt));
            Add(Review, RsT("produces"), SignalNode);

            foreach (var id in run.InitialSources) Referenced(id, "initial");
        }

        // What MFSSIA and the sources gave: per get_records call, the authentication outcome and the response(s).
        public void Evidence()
        {
            foreach (var step in (run.Done["steps"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(step["tool"]) != "get_records" || step["evidence"] is not JsonObject evidence) continue;
                if (Text(evidence["source_id"]) is not { } source || evidence["error"] is not null) continue;
                Referenced(source, null);
                var call = $"{Esc(source)}:{_responses.GetValueOrDefault(source)?.Count ?? 0}";

                if (evidence["access"] is JsonObject access)
                {
                    var outcome = Iri($"urn:eval:{Esc(run.ReviewId)}:auth:{call}");
                    Add(outcome, A, RsT("AuthenticationOutcome"));
                    Add(outcome, RsT("outcomeType"),
                        access["access"] is JsonValue v && v.TryGetValue(out bool granted) && granted
                            ? RsT("Granted") : RsT("RefusedInvalidResponse"));
                    _authentication[source] = outcome;
                }

                var state = Text(evidence["state"]);
                var records = (evidence["records"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                var absence = (evidence["absence_statements"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                if (records.Count > 0)
                {
                    var response = Response(source, call, "RecordResponse");
                    foreach (var record in records)
                        if (Record(source, record) is { } r) Add(response, RsT("returnedRecord"), r);
                }
                foreach (var statement in absence) Absence(source, statement);
                if (state == "empty_response") Response(source, call, "EmptyDataResponse");
                if (state == "source_error" || (state == "access_refused" && evidence["http_status"] is not null))
                    Response(source, call, "ErrorResponse");
            }
        }

        // The review signal of submit_signal.
        public void Claims()
        {
            Add(SignalNode, A, RsT("ReviewSignal"));
            if (run.Done["signal"] is not JsonObject signal)
            {
                Problems.Add("No review signal");
                return;
            }

            var i = 0;
            foreach (var status in (signal["source_statuses"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var id = Text(status["source_id"]) ?? "";
                var node = Iri($"urn:eval:{Esc(run.ReviewId)}:source-status:{i++}");
                Add(SignalNode, RsT("hasSourceStatus"), node);
                Add(node, A, RsT("SourceStatus"));
                var referenced = Referenced(id, Text(status["origin"]));
                if (Text(status["referenced_in"]) is { } mention) Add(referenced, RsT("referencedIn"), RecordIri(mention));
                Add(node, RsT("aboutSource"), referenced);
                if (status["data_retrieved"] is JsonValue d && d.TryGetValue(out bool retrieved))
                    Add(node, RsT("retrievalState"), RsT(retrieved ? "DataRetrieved" : "NoDataRetrieved"));
                if (Text(status["reason"]) is { } reason)
                    Add(node, RsT("dataRetrievalFailureReason"), Code(SourceReasons, reason, "source reason"));
                foreach (var response in _responses.GetValueOrDefault(id) ?? []) Add(node, RsT("hasResponse"), response);
                if (_authentication.GetValueOrDefault(id) is { } outcome) Add(node, RsT("hasAuthenticationOutcome"), outcome);
            }

            i = 0;
            foreach (var status in (signal["fact_statuses"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var node = Iri($"urn:eval:{Esc(run.ReviewId)}:fact-status:{i++}");
                Add(SignalNode, RsT("hasFactStatus"), node);
                Add(node, A, RsT("FactStatus"));
                Add(node, RsT("aboutFact"), Fact(Text(status["fact"]) ?? ""));
                if (status["confirmed"] is JsonValue c && c.TryGetValue(out bool confirmed))
                    Add(node, RsT("confirmationState"), RsT(confirmed ? "Confirmed" : "Unconfirmed"));
                foreach (var id in Ids(status["record_ids"])) Add(node, ProvT("wasDerivedFrom"), RecordIri(id));
                if (Text(status["reason"]) is { } reason)
                    Add(node, RsT("factReason"), Code(FactReasons, reason, "fact reason"));
            }

            i = 0;
            foreach (var issue in (signal["issues"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var node = Iri($"urn:eval:{Esc(run.ReviewId)}:issue:{i++}");
                Add(SignalNode, RsT("hasDetectedIssue"), node);
                Add(node, A, RsT("DetectedIssue"));
                Add(node, RsT("concernsFact"), Fact(Text(issue["fact"]) ?? ""));
                Add(node, RsT("affectsMedication"), MedicationNode);
                if (Text(issue["description"]) is { } text) Add(node, RsT("issueText"), Graph.CreateLiteralNode(text));
                foreach (var id in Ids(issue["record_ids"])) Add(node, ProvT("wasDerivedFrom"), RecordIri(id));
            }

            foreach (var outcome in Ids(signal["outcome"]))
                Add(SignalNode, RsT("reportedOutcome"), Code(Outcomes, outcome, "outcome"));
        }

        private INode RequiredFact(string name)
        {
            var node = Iri($"urn:eval:fact:{Esc(name.ToLowerInvariant())}");
            Add(node, A, RsT("RequiredFact"));
            Add(node, RsT("requiredBy"), Policy);
            Add(node, RsT("factMetric"), Graph.CreateLiteralNode(name));
            _facts[name] = node;
            return node;
        }

        // A fact named in the signal: the required fact of that name, or else a fact the policy does not require.
        private INode Fact(string name) =>
            _facts.TryGetValue(name, out var node) ? node : Iri($"urn:eval:fact:{Esc(name.ToLowerInvariant())}");

        // The source in the role it plays in this review (rs:ReferencedSource), and the data source behind it.
        private INode Referenced(string id, string? origin)
        {
            if (!_referenced.TryGetValue(id, out var node))
            {
                node = Iri($"urn:eval:{Esc(run.ReviewId)}:referenced:{Esc(id)}");
                Add(node, A, RsT("ReferencedSource"));
                Add(node, RsT("inReview"), Review);
                Add(node, RsT("playedBy"), Source(id));
                var initial = run.InitialSources.Contains(id);
                Add(node, RsT("sourceOrigin"),
                    initial ? RsT("Initial") : Code(Origins, origin ?? "discovered", "source origin"));
                _referenced[id] = node;
            }
            return node;
        }

        private INode Source(string id)
        {
            var node = Iri($"urn:eval:source:{Esc(id)}");
            Add(node, A, RsT((run.IsPhr ?? (s => s.StartsWith("phr", StringComparison.OrdinalIgnoreCase)))(id)
                ? "PHRDataSource" : "EHRDataSource"));
            return node;
        }

        private INode Response(string source, string call, string type)
        {
            var node = Iri($"urn:eval:{Esc(run.ReviewId)}:response:{call}:{type}");
            Add(node, A, RsT(type));
            Add(node, RsT("respondedBy"), Source(source));
            (_responses.TryGetValue(source, out var list) ? list : _responses[source] = []).Add(node);
            return node;
        }

        private INode? Record(string source, JsonObject record)
        {
            if (Text(record["id"]) is not { } id) return null;
            var node = RecordIri(id);
            var phr = (run.IsPhr ?? (s => s.StartsWith("phr", StringComparison.OrdinalIgnoreCase)))(source);
            Add(node, A, RsT(phr ? "PHR" : "EHR"));
            Add(node, RsT("providedBy"), Source(source));
            if (Text(record["recordTime"]) is { } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var time))
                Add(node, RsT("recordTimestamp"), Time(time));
            return node;
        }

        // A signed absence statement is a response of its own; its id (<source>/absence/<type>) is how it is cited.
        private void Absence(string source, JsonObject statement)
        {
            var node = Text(statement["id"]) is { } id ? RecordIri(id) : Graph.CreateBlankNode();
            Add(node, A, RsT("SignedAbsenceStatement"));
            Add(node, RsT("respondedBy"), Source(source));
            if (Text(statement["signature"]) is { } signature) Add(node, RsT("signature"), Graph.CreateLiteralNode(signature));
            if (Text(statement["patientDid"]) is { } patient) Add(node, RsT("forPatient"), Iri(patient));
            if (Text(statement["recordType"]) is { } type) Add(node, RsT("recordType"), Graph.CreateLiteralNode(type));
            foreach (var (field, property) in new[] { ("periodStart", "periodStart"), ("periodEnd", "periodEnd") })
                if (Text(statement[field]) is { } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var time))
                    Add(node, RsT(property), Time(time));
            (_responses.TryGetValue(source, out var list) ? list : _responses[source] = []).Add(node);
        }

        private INode Code(Dictionary<string, string> codes, string code, string what)
        {
            if (codes.TryGetValue(code, out var local)) return RsT(local);
            Problems.Add($"Unknown {what}: {code}");
            return Iri($"urn:eval:unknown:{Esc(code)}");
        }

        private INode RecordIri(string id) => Iri($"urn:eval:record:{Esc(id)}");
        private INode A => Graph.CreateUriNode(new Uri(RdfSpecsHelper.RdfType));
        private INode RsT(string local) => Iri(Rs + local);
        private INode RxT(string local) => Iri(Rx + local);
        private INode ProvT(string local) => Iri(Prov + local);
        private INode Iri(string iri) => Graph.CreateUriNode(new Uri(iri));
        private INode Time(DateTimeOffset t) => Graph.CreateLiteralNode(
            t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            new Uri(XmlSpecsHelper.XmlSchemaDataTypeDateTime));
        private void Add(INode s, INode p, INode o) => Graph.Assert(new Triple(s, p, o));
    }

    private static string Esc(string s) => Uri.EscapeDataString(s);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static IEnumerable<string> Ids(JsonNode? node) =>
        (node as JsonArray ?? []).Select(Text).OfType<string>();
}

// The graph, and what could not be mapped to the ontology (unknown codes, a missing signal).
public sealed record SignalGraphResult(IGraph Graph, IReadOnlyList<string> Problems);

using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Mock.Hospital.Api;

// What the source holds and how it answers. The base state is read from the test-data file of
// the source; a test case (POST /test-case) starts again from the base state and changes it.
public sealed class SourceState
{
    private readonly SourceConfig _config;
    private readonly Dictionary<string, List<JsonObject>> _base;
    private readonly Dictionary<string, string> _dids;
    private readonly object _lock = new();
    private SourceResponse _current;

    public SourceState(SourceConfig config)
    {
        _config = config;
        _base = Load(config);
        _dids = LoadDids(config.PatientsFile);
        _current = BaseResponse();
    }

    // Requests and answers identify a patient by the DID of test-data/patient/data.yaml; the test-data
    // files and the test case name the patient by the fixture key (patient1, ...).
    public string? KeyOf(string did) => _dids.FirstOrDefault(e => e.Value == did).Key;

    public string DidOf(string key) => _dids.GetValueOrDefault(key, key);

    public sealed record Absence(string RecordType, int FromDay, int ToDay, string Signature, string? Patient);

    // The response the source gives to a data request in the current test case (rs:DataSourceResponse).
    public sealed record SourceResponse(
        DateOnly ReviewDate,
        ResponseType Type,
        int TimeoutSeconds,
        Dictionary<string, List<JsonObject>> Records,
        Dictionary<string, List<Absence>> Absences,
        Dictionary<string, string> RespondAs);

    public SourceResponse Current
    {
        get { lock (_lock) return _current; }
    }

    public void Reset()
    {
        lock (_lock) _current = BaseResponse();
    }

    // Body: {reviewDate?, mode?, timeoutSeconds?, remove?: {patient: [match]}, add?: {patient: [record]},
    //        absences?: {patient: [{recordType, fromDay, toDay, signature: valid|invalid|none, patient?}]},
    //        respondAs?: {patient: otherPatient}}
    public void Apply(JsonObject body)
    {
        var s = BaseResponse();
        var reviewDate = body["reviewDate"] is { } rd ? DateOnly.Parse(rd.GetValue<string>()) : s.ReviewDate;
        var type = ParseType(body["mode"]?.GetValue<string>() ?? "records");
        var timeout = (int)(body["timeoutSeconds"]?.GetValue<long>() ?? 120);

        foreach (var (patient, matches) in Entries(body["remove"]))
        {
            var list = s.Records.GetValueOrDefault(patient) ?? [];
            list.RemoveAll(r => matches!.AsArray().Any(m => Matches(r, m!.AsObject())));
        }

        foreach (var (patient, added) in Entries(body["add"]))
        {
            var list = s.Records.TryGetValue(patient, out var l) ? l : s.Records[patient] = [];
            foreach (var r in added!.AsArray()) list.Add(r!.DeepClone().AsObject());
            AssignIds(patient, list);
        }

        var absences = new Dictionary<string, List<Absence>>();
        foreach (var (patient, items) in Entries(body["absences"]))
        {
            absences[patient] = items!.AsArray().Select(a => new Absence(
                a!["recordType"]!.GetValue<string>(),
                (int)a["fromDay"]!.GetValue<long>(),
                (int)a["toDay"]!.GetValue<long>(),
                a["signature"]?.GetValue<string>() ?? "valid",
                a["patient"]?.GetValue<string>())).ToList();
        }

        var respondAs = Entries(body["respondAs"]).ToDictionary(e => e.Key, e => e.Value!.GetValue<string>());

        lock (_lock) _current = s with
        {
            ReviewDate = reviewDate, Type = type, TimeoutSeconds = timeout, Absences = absences, RespondAs = respondAs,
        };
    }

    public object Describe()
    {
        var s = Current;
        return new
        {
            source = _config.SourceId,
            reviewDate = s.ReviewDate.ToString("yyyy-MM-dd"),
            mode = Name(s.Type),
            records = s.Records.ToDictionary(e => e.Key, e => e.Value.Count),
            absences = s.Absences.ToDictionary(e => e.Key, e => e.Value.Count),
            respondAs = s.RespondAs,
        };
    }

    // The name of a response type in the "mode" of a test case body and in GET /test-case/state: records, empty, error, timeout, unavailable.
    public static string Name(ResponseType type) => type.ToString().ToLowerInvariant();

    private static ResponseType ParseType(string name) =>
        Enum.GetValues<ResponseType>().Where(m => Name(m) == name).Cast<ResponseType?>().FirstOrDefault()
        ?? throw new ArgumentException($"mode must be one of {string.Join(", ", Enum.GetValues<ResponseType>().Select(Name))}");

    private SourceResponse BaseResponse() => new(
        _config.ReviewDate, ResponseType.Records, 120,
        _base.ToDictionary(e => e.Key, e => e.Value.Select(r => r.DeepClone().AsObject()).ToList()),
        [], []);

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Entries(JsonNode? node) =>
        node is JsonObject o ? o.ToList() : [];

    private static bool Matches(JsonObject record, JsonObject match) =>
        match.All(m => JsonNode.DeepEquals(record[m.Key], m.Value));

    private void AssignIds(string patient, List<JsonObject> records)
    {
        for (var i = 0; i < records.Count; i++)
            records[i]["id"] ??= $"{_config.SourceId}/{patient}/{i + 1}";
    }

    // test-data/<source>/data.yaml: patients: {patientN: [record, ...]}. The PHR file (test-data/patient)
    // holds per patient a mapping whose "phr" entry is the record list.
    private Dictionary<string, List<JsonObject>> Load(SourceConfig config)
    {
        var root = ReadYaml(config.DataFile);
        var result = new Dictionary<string, List<JsonObject>>();
        foreach (var (patient, node) in root["patients"]?.AsObject() ?? [])
        {
            var records = node switch
            {
                JsonArray a => a,
                JsonObject o => o["phr"] as JsonArray ?? [],
                _ => [],
            };
            var list = records.Select(r => r!.DeepClone().AsObject()).ToList();
            AssignIds(patient, list);
            result[patient] = list;
        }
        return result;
    }

    // test-data/patient/data.yaml: patients: {patientN: {did, ...}}.
    private static Dictionary<string, string> LoadDids(string patientsFile) =>
        (ReadYaml(patientsFile)["patients"]?.AsObject() ?? [])
            .Where(p => p.Value?["did"] is not null)
            .ToDictionary(p => p.Key, p => p.Value!["did"]!.GetValue<string>());

    private static JsonObject ReadYaml(string path)
    {
        var yaml = new YamlStream();
        using (var reader = new StreamReader(path)) yaml.Load(reader);
        return (JsonObject)ToJson(yaml.Documents[0].RootNode)!;
    }

    private static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlMappingNode m => new JsonObject(m.Children.Select(kv =>
            KeyValuePair.Create(((YamlScalarNode)kv.Key).Value!, ToJson(kv.Value)))),
        YamlSequenceNode s => new JsonArray(s.Children.Select(ToJson).ToArray()),
        YamlScalarNode sc => Scalar(sc),
        _ => null,
    };

    // Quoted scalars stay strings; plain scalars become numbers, booleans or null where they read as such.
    private static JsonNode? Scalar(YamlScalarNode sc)
    {
        var v = sc.Value;
        if (sc.Style != ScalarStyle.Plain) return JsonValue.Create(v);
        if (v is null or "" or "~" or "null") return null;
        if (v == "true") return JsonValue.Create(true);
        if (v == "false") return JsonValue.Create(false);
        if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
        return JsonValue.Create(v);
    }
}

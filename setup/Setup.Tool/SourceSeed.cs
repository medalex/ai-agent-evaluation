using EHealth.Lab.Models;
using EHealth.PatientApi.Models;
using Microsoft.EntityFrameworkCore;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using HospitalAllergy = EHealth.Hospital.Models.AllergyRecord;
using HospitalDb = EHealth.Hospital.Data.AppDbContext;
using LabDb = EHealth.Lab.Data.AppDbContext;
using PatientAllergy = EHealth.PatientApi.Models.AllergyRecord;
using PatientDb = EHealth.PatientApi.Data.AppDbContext;

namespace Setup.Tool;

// Seeds the databases of the data source APIs with test-data (seed-sources): one SQLite file per source,
// <out>/<source>/data.db, written through the API's own EF Core model. The source containers use these files
// (ConnectionStrings__Default in setup/sources-compose.yml). Existing files are replaced.
//   phr        ehealth-patient-api   the patients of test-data/patient (id) and their PHR entries
//   hospital   ehealth-hospital-api  allergies
//   lab-a/b/c  ehealth-lab-api       lab results
// A record's time is day 0 plus its day offset; day 0 is the review date (00:00 UTC). The commitments of
// records (committed: true) are not published here.
public static class SourceSeed
{
    private const string PatientDidPrefix = "did:mfssia:patient:";
    private static readonly string[] Labs = ["lab-a", "lab-b", "lab-c"];

    public static async Task<int> SeedAsync(string root, string outDir, DateOnly reviewDate)
    {
        var day0 = reviewDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var patients = Read<PatientFile>(root, "patient").Patients;
        foreach (var (key, p) in patients)
            if (!Guid.TryParse(p.Id, out var id) || p.Did != PatientDidPrefix + id)
                throw new InvalidDataException($"test-data/patient: {key} needs an id (GUID) and the DID {PatientDidPrefix}<id>");
        Guid IdOf(string key, string file) => patients.TryGetValue(key, out var p)
            ? Guid.Parse(p.Id)
            : throw new InvalidDataException($"test-data/{file}: patient {key} is not in test-data/patient");

        await Write<PatientDb>(outDir, "phr", o => new PatientDb(o), db =>
        {
            foreach (var (key, p) in patients)
            {
                // The test data hold no personal details; the key names the patient.
                db.Patients.Add(new Patient
                {
                    Id = Guid.Parse(p.Id), FirstName = key, LastName = "", Email = "", Gender = Gender.Other,
                });
                foreach (var r in p.Phr)
                {
                    var record = new Fields(r, "patient", key);
                    switch (record.Type)
                    {
                        case "note":
                            db.PhrNotes.Add(new PhrNote
                            {
                                PatientId = Guid.Parse(p.Id), Text = record.Get("text"), RecordedAt = record.Time(day0),
                            });
                            break;
                        case "allergy":
                            db.AllergyRecords.Add(new PatientAllergy
                            {
                                PatientId = Guid.Parse(p.Id), Substance = record.Get("substance"),
                                SnomedCode = record.Find("code") ?? "", Source = "phr", RecordedAt = record.Time(day0),
                            });
                            break;
                        default:
                            throw record.Unexpected();
                    }
                }
            }
            return db.ChangeTracker.Entries().Count();
        });

        await Write<HospitalDb>(outDir, "hospital", o => new HospitalDb(o), db =>
        {
            foreach (var (key, records) in Read<SourceFile>(root, "hospital").Patients)
                foreach (var r in records)
                {
                    var record = new Fields(r, "hospital", key);
                    if (record.Type != "allergy") throw record.Unexpected();
                    db.AllergyRecords.Add(new HospitalAllergy
                    {
                        PatientId = IdOf(key, "hospital"), Substance = record.Get("substance"),
                        SnomedCode = record.Find("code") ?? "", CodeSystem = record.Find("codeSystem") ?? "",
                        Source = "hospital", RecordedAt = record.Time(day0),
                    });
                }
            return db.ChangeTracker.Entries().Count();
        });

        foreach (var lab in Labs)
        {
            await Write<LabDb>(outDir, lab, o => new LabDb(o), db =>
            {
                foreach (var (key, records) in Read<SourceFile>(root, lab).Patients)
                    foreach (var r in records)
                    {
                        var record = new Fields(r, lab, key);
                        if (record.Type != "lab_result") throw record.Unexpected();
                        var result = new LabResult
                        {
                            Id = Guid.NewGuid(), PatientId = IdOf(key, lab), LoincCode = record.Find("loinc") ?? "",
                            Metric = record.Get("metric"), Formula = EGfrFormula.Other,
                            Value = decimal.Parse(record.Get("value"), System.Globalization.CultureInfo.InvariantCulture),
                            Unit = record.Get("unit"), MeasuredBy = lab, MeasuredAt = record.Time(day0),
                        };
                        result.LeafHash = LabResult.ComputeLeafHash(
                            result.Id, result.PatientId, result.LoincCode, result.Value, result.Unit);
                        db.LabResults.Add(result);
                    }
                return db.ChangeTracker.Entries().Count();
            });
        }

        Console.WriteLine($"Source databases seeded in {outDir} (day 0 = {reviewDate:yyyy-MM-dd})");
        return 0;
    }

    // Writes a new database file for one source: schema from the API's model, then the records fill adds.
    private static async Task Write<TDb>(string outDir, string source, Func<DbContextOptions<TDb>, TDb> create,
        Func<TDb, int> fill) where TDb : DbContext
    {
        var dir = Path.Combine(outDir, source);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "data.db");
        foreach (var file in new[] { path, path + "-journal", path + "-wal", path + "-shm" })
            File.Delete(file);

        var options = new DbContextOptionsBuilder<TDb>().UseSqlite($"Data Source={path};Pooling=False").Options;
        await using var db = create(options);
        await db.Database.EnsureCreatedAsync();
        var count = fill(db);
        await db.SaveChangesAsync();
        Console.WriteLine($"{source}: {count} rows -> {path}");
    }

    private static T Read<T>(string root, string source) =>
        new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build()
            .Deserialize<T>(File.ReadAllText(Path.Combine(root, "test-data", source, "data.yaml")));

    // One record of a test-data file: a YAML mapping of scalars, read as strings.
    private sealed class Fields(Dictionary<string, object?> values, string file, string patient)
    {
        public string Type => Get("type");

        public string? Find(string name) => values.TryGetValue(name, out var v) ? v?.ToString() : null;

        public string Get(string name) => Find(name)
            ?? throw new InvalidDataException($"test-data/{file}: a record of {patient} has no {name}");

        public DateTime Time(DateTime day0) => day0.AddDays(int.Parse(Get("day")));

        public InvalidDataException Unexpected() =>
            new($"test-data/{file}: record type {Type} of {patient} is not supported by this source");
    }

    private sealed class PatientFile
    {
        public Dictionary<string, PatientEntry> Patients { get; set; } = [];
    }

    private sealed class PatientEntry
    {
        public string Id { get; set; } = "";
        public string Did { get; set; } = "";
        public List<Dictionary<string, object?>> Phr { get; set; } = [];
    }

    private sealed class SourceFile
    {
        public Dictionary<string, List<Dictionary<string, object?>>> Patients { get; set; } = [];
    }
}

using System.Text.Json.Nodes;
using Agent.Tools;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Setup.Tool;

// Publishes the base data-sharing consents (test-data/patient/data.yaml): one rx:DataSharingConsent
// per patient (by DID) and custodian, via POST consents/publish. The dates are fixed, so publishing again
// writes the same content, which MFSSIA skips. Then runs the MFSSIA access check
// (POST physician-access/check, run id "setup") for the physician of test-data/hospital/data.yaml on
// every patient and custodian and waits until access is granted everywhere: the base state of the cases.
public static class ConsentSetup
{
    private const string GrantedAt = "2026-01-01T00:00:00.000Z";
    private const string ValidUntil = "2126-01-01T00:00:00.000Z";

    public static async Task<int> PublishAsync(MfssiaClient mfssia, string root, int timeoutSeconds = 120)
    {
        var yaml = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var patients = yaml.Deserialize<PatientFile>(
            await File.ReadAllTextAsync(Path.Combine(root, "test-data", "patient", "data.yaml"))).Patients;
        var physician = yaml.Deserialize<HospitalFile>(
            await File.ReadAllTextAsync(Path.Combine(root, "test-data", "hospital", "data.yaml"))).Physician;

        var pairs = new List<(string Patient, string Custodian)>();
        foreach (var (key, patient) in patients)
        {
            var patientId = patient.Did; // the patient is identified by the DID
            foreach (var custodian in patient.Consent.Custodians)
            {
                var res = await mfssia.PostAsync("consents/publish", new JsonObject
                {
                    ["consentId"] = $"{key}-{custodian}",
                    ["patientId"] = patientId,
                    ["organizationId"] = patient.Consent.Organization,
                    ["custodianId"] = custodian,
                    ["grantedAt"] = GrantedAt,
                    ["validUntil"] = ValidUntil,
                });
                Console.WriteLine($"Consent {patientId} -> {custodian} for {patient.Consent.Organization}: UAL={res?["UAL"]}");
                pairs.Add((patientId, custodian));
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var pending = pairs;
        while (true)
        {
            var refused = new List<(string Patient, string Custodian, string? Reason)>();
            foreach (var (patientId, custodian) in pending)
            {
                var decision = await mfssia.PostAsync("physician-access/check", new JsonObject
                {
                    ["doctorId"] = physician.Id,
                    ["patientId"] = patientId,
                    ["custodianId"] = custodian,
                    ["runId"] = "setup",
                });
                if (decision?["access"]?.GetValue<bool>() != true)
                    refused.Add((patientId, custodian, decision?["reason"]?.ToString()));
            }
            if (refused.Count == 0) break;
            if (DateTime.UtcNow >= deadline)
            {
                foreach (var (patientId, custodian, reason) in refused)
                    Console.Error.WriteLine($"Access refused: {patientId} -> {custodian}: {reason}");
                return 1;
            }
            pending = refused.Select(r => (r.Patient, r.Custodian)).ToList();
            await Task.Delay(TimeSpan.FromSeconds(5));
        }

        Console.WriteLine($"Access granted for {physician.Name} on all {pairs.Count} patient-custodian pairs");
        return 0;
    }

    private sealed class PatientFile
    {
        public Dictionary<string, PatientEntry> Patients { get; set; } = [];
    }

    private sealed class PatientEntry
    {
        public string Did { get; set; } = "";
        public ConsentEntry Consent { get; set; } = new();
    }

    private sealed class ConsentEntry
    {
        public string Organization { get; set; } = "";
        public List<string> Custodians { get; set; } = [];
    }

    private sealed class HospitalFile
    {
        public PhysicianEntry Physician { get; set; } = new();
    }

    private sealed class PhysicianEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Organization { get; set; } = "";
    }
}

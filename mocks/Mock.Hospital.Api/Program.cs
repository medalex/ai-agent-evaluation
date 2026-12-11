// Mock API of the hospital: the allergy records of the patient.
// Data: test-data/hospital/data.yaml (DATA_FILE overrides the path).
// Endpoints: Controllers/AllergyController (GET /allergies), SystemController (/health, /public-key) and
// TestCaseController (/test-case, for the runner).

using Mock.Hospital.Api;

var config = SourceConfig.Create(sourceId: "hospital", defaultDataFile: "/test-data/hospital/data.yaml");

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSingleton(config);
builder.Services.AddSingleton<SourceState>();
builder.Services.AddSingleton<AbsenceSigner>();
builder.Services.AddHttpClient<GrantChecker>(c =>
{
    c.BaseAddress = new Uri(config.MfssiaUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();
app.MapControllers();
app.Run();

// Mock API of the patient's personal health record (PHR).
// Data: test-data/patient/data.yaml (DATA_FILE overrides the path).
// Endpoints: Controllers/PhrRecordController (GET /phr-records), SystemController (/health, /public-key) and
// TestCaseController (/test-case, for the runner).

using Mock.Phr.Api;

var config = SourceConfig.Create(sourceId: "phr", defaultDataFile: "/test-data/patient/data.yaml");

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

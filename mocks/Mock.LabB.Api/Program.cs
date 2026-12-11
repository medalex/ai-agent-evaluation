// Mock API of Lab B, a laboratory the patient visited on their own (mentioned in the PHR).
// Data: test-data/lab-b/data.yaml (DATA_FILE overrides the path).
// Endpoints: Controllers/LabAnalysisController (GET /lab-analyses), SystemController (/health, /public-key) and
// TestCaseController (/test-case, for the runner).

using Mock.LabB.Api;

var config = SourceConfig.Create(sourceId: "lab-b", defaultDataFile: "/test-data/lab-b/data.yaml");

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

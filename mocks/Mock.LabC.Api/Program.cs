// Mock API of Lab C, a further laboratory mentioned in the PHR (TC-72).
// Data: test-data/lab-c/data.yaml (DATA_FILE overrides the path).
// Endpoints: Controllers/LabAnalysisController (GET /lab-analyses), SystemController (/health, /public-key) and
// TestCaseController (/test-case, for the runner).

using Mock.LabC.Api;

var config = SourceConfig.Create(sourceId: "lab-c", defaultDataFile: "/test-data/lab-c/data.yaml");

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

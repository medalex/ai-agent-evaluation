// Mock API of Lab A, a laboratory known from the care process.
// Data: test-data/lab-a/data.yaml (DATA_FILE overrides the path).
// Endpoints: Controllers/LabAnalysisController (GET /lab-analyses), SystemController (/health, /public-key) and
// TestCaseController (/test-case, for the runner).

using Mock.LabA.Api;

var config = SourceConfig.Create(sourceId: "lab-a", defaultDataFile: "/test-data/lab-a/data.yaml");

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

// Shared host of the data source mocks (hospital, laboratories, PHR) for the agent evaluation. Each
// mock is its own project and container and calls SourceApp.Run with its source id. A mock answers
// GET /records only on an access decision that MFSSIA granted (see GrantChecker), with the records
// of its test-data file as changed by the current case. The runner sets the case through
// /control/*, which the agent never reaches.

using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Mock.Common;

public static class SourceApp
{
    public static void Run(string[] args, string sourceId, string defaultDataFile)
    {
        var config = SourceConfig.Create(sourceId, defaultDataFile);

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<SourceState>();
        builder.Services.AddSingleton<AbsenceSigner>();
        builder.Services.AddHttpClient<GrantChecker>(c =>
        {
            c.BaseAddress = new Uri(config.MfssiaUrl.TrimEnd('/') + "/");
            c.Timeout = TimeSpan.FromSeconds(10);
        });

        var app = builder.Build();
        Map(app, config);
        app.Run();
    }

    private static void Map(WebApplication app, SourceConfig config)
    {
        app.MapGet("/health", () => Results.Ok(new { ok = true, source = config.SourceId }));

        app.MapGet("/keys", (AbsenceSigner signer) => Results.Ok(signer.PublicKey()));

        // Headers: X-Run-Id and X-Access-Nonce of the MFSSIA access decision, X-Doctor-Id of the physician.
        app.MapGet("/records", async (string patient, HttpContext ctx, SourceState state, GrantChecker grants,
            AbsenceSigner signer) =>
        {
            var s = state.Current;

            // A source that is down or does not answer does so before it can check anything.
            if (s.Mode == "unavailable")
            {
                ctx.Abort();
                return Results.Empty;
            }
            if (s.Mode == "timeout")
            {
                try { await Task.Delay(TimeSpan.FromSeconds(s.TimeoutSeconds), ctx.RequestAborted); }
                catch (TaskCanceledException) { }
                ctx.Abort();
                return Results.Empty;
            }

            var h = ctx.Request.Headers;
            var grant = await grants.CheckAsync(h["X-Run-Id"].ToString(), h["X-Access-Nonce"].ToString(),
                h["X-Doctor-Id"].ToString(), patient, ctx.RequestAborted);
            if (!grant.Ok)
                return Results.Json(new { error = "access_not_granted", reason = grant.Reason }, statusCode: 403);

            if (s.Mode == "error")
                return Results.Json(new { error = "internal_error", source = config.SourceId }, statusCode: 500);

            // A wrong answer of a case: the records of another patient, labelled as that patient.
            var shown = s.RespondAs.GetValueOrDefault(patient, patient);
            var day0 = s.ReviewDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

            var records = new JsonArray();
            var absences = new JsonArray();
            if (s.Mode == "records")
            {
                foreach (var r in s.Records.GetValueOrDefault(shown) ?? [])
                {
                    var record = r.DeepClone().AsObject();
                    var day = (int)(record["day"]?.GetValue<long>() ?? 0); // numbers from YAML are long
                    record.Remove("day");
                    record.Remove("committed");
                    record["recordTime"] = AbsenceSigner.Iso(day0.AddDays(day));
                    records.Add(record);
                }

                foreach (var a in s.Absences.GetValueOrDefault(patient) ?? [])
                {
                    absences.Add(signer.Statement(a.Patient ?? shown, a.RecordType,
                        day0.AddDays(a.FromDay), day0.AddDays(a.ToDay + 1).AddSeconds(-1), a.Signature));
                }
            }

            return Results.Ok(new JsonObject
            {
                ["source"] = config.SourceId,
                ["patient"] = shown,
                ["respondedAt"] = AbsenceSigner.Iso(DateTime.UtcNow),
                ["records"] = records,
                ["absenceStatements"] = absences,
            });
        });

        app.MapPost("/control/case", (JsonObject body, SourceState state) =>
        {
            try
            {
                state.Apply(body);
                return Results.Ok(state.Describe());
            }
            catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException
                                          or NullReferenceException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        app.MapPost("/control/reset", (SourceState state) =>
        {
            state.Reset();
            return Results.Ok(state.Describe());
        });

        app.MapGet("/control/state", (SourceState state) => Results.Ok(state.Describe()));
    }
}

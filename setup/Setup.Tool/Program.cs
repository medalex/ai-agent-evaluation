// Setup of the evaluation environment, run by setup/up.sh after the stack is up:
//   publish-policy     publish test-data/policy/metformin-policy.json into the DKG
//   publish-consents   publish the base consents of test-data/patient and check that MFSSIA grants
//                      the physician of test-data/hospital access to every patient and custodian
//   check-policy       run get_policy for metformin and compare it with expected/get_policy-metformin.json
//   seed-sources       write the databases of the data source APIs from test-data (SourceSeed), to --out
//                      (default setup/.data), with day 0 = --review-date (default today, UTC)
// Options: --root <repository folder> (default: the nearest folder above the current one that holds
// test-data), --base-url <MFSSIA API> (default: MFSSIA_URL or http://localhost:4000/api).

using Agent.Tools;
using Setup.Tool;

string? Option(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var command = args.FirstOrDefault(a => !a.StartsWith("--"));
var root = Option("--root") ?? FindRoot(Directory.GetCurrentDirectory());
var mfssia = MfssiaClient.Create(Option("--base-url"));

try
{
    return command switch
    {
        "publish-policy" => await PolicySetup.PublishAsync(mfssia, root),
        "publish-consents" => await ConsentSetup.PublishAsync(mfssia, root),
        "check-policy" => await PolicySetup.CheckAsync(mfssia, root),
        "seed-sources" => await SourceSeed.SeedAsync(root, Option("--out") ?? Path.Combine(root, "setup", ".data"),
            Option("--review-date") is { } date ? DateOnly.Parse(date) : DateOnly.FromDateTime(DateTime.UtcNow)),
        _ => Usage(),
    };
}
catch (HttpRequestException e)
{
    Console.Error.WriteLine($"MFSSIA request failed: {e.Message}");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("Usage: Setup.Tool publish-policy|publish-consents|check-policy|seed-sources [--root <dir>] [--base-url <url>] [--out <dir>] [--review-date <yyyy-mm-dd>]");
    return 2;
}

static string FindRoot(string start)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "test-data"))) return dir.FullName;
    throw new InvalidOperationException("No folder with test-data above the current one; pass --root");
}

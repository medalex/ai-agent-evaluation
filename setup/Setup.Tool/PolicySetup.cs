using System.Text.Json.Nodes;

namespace Setup.Tool;

public static class PolicySetup
{
    // Publishes the policy as an rx:ClinicalPolicy asset via POST rx-governance/policies?direct=true,
    // the setup (genesis) path of MFSSIA that skips the DAO vote. A policy whose code is already in
    // the DKG is not published again. Then waits until the policy can be read back.
    public static async Task<int> PublishAsync(MfssiaClient mfssia, string root, int timeoutSeconds = 120)
    {
        var policy = JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(root, "test-data", "policy", "metformin-policy.json")))!.AsObject();
        var policyId = $"urn:rx:policy:{policy["code"]!.GetValue<string>()}";

        if ((await PolicyIdsAsync(mfssia)).Contains(policyId))
        {
            Console.WriteLine($"{policyId} already in the DKG");
            return 0;
        }

        var res = await mfssia.PostAsync("rx-governance/policies?direct=true", policy);
        Console.WriteLine($"Published {policyId}: UAL={res?["UAL"]}");

        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            if ((await PolicyIdsAsync(mfssia)).Contains(policyId))
            {
                Console.WriteLine($"{policyId} readable from the DKG");
                return 0;
            }
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        Console.Error.WriteLine($"{policyId} not readable from the DKG after {timeoutSeconds} s");
        return 1;
    }

    private static async Task<HashSet<string>> PolicyIdsAsync(MfssiaClient mfssia) =>
        MfssiaClient.Rows(await mfssia.GetAsync("rx-governance/policies"))
            .Select(r => MfssiaClient.Term(r, "id"))
            .OfType<string>()
            .ToHashSet();
}

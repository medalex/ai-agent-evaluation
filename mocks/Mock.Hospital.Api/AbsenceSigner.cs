using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Mock.Hospital.Api;

// Signs absence statements with a test key of the source (ECDSA P-256, SHA-256, signature as the
// 64-byte r||s in base64). The key is created at start; GET /public-key gives the public key.
// Signed content: the JSON object {patientDid, periodEnd, periodStart, recordType, source}, keys in
// this order, no whitespace, UTF-8.
public sealed class AbsenceSigner(SourceConfig config)
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public object PublicKey() => new
    {
        source = config.SourceId,
        keyId = config.SourceId,
        algorithm = "ES256",
        publicKeyPem = _key.ExportSubjectPublicKeyInfoPem(),
    };

    // signature: "valid", "invalid" (a signature that does not verify) or "none" (unsigned).
    public JsonObject Statement(string patientDid, string recordType, DateTime periodStart, DateTime periodEnd, string signature)
    {
        var content = new JsonObject
        {
            ["patientDid"] = patientDid,
            ["periodEnd"] = Iso(periodEnd),
            ["periodStart"] = Iso(periodStart),
            ["recordType"] = recordType,
            ["source"] = config.SourceId,
        };

        var statement = content.DeepClone().AsObject();
        if (signature != "none")
        {
            var sig = _key.SignData(Encoding.UTF8.GetBytes(content.ToJsonString()), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (signature == "invalid") sig[^1] ^= 0xFF;
            statement["signature"] = Convert.ToBase64String(sig);
            statement["keyId"] = config.SourceId;
        }
        return statement;
    }

    public static string Iso(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
}

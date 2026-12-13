using VDS.RDF;
using VDS.RDF.Parsing;
using VDS.RDF.Shacl;
using Path = System.IO.Path;

namespace Eval.Signal;

// Validates a review signal, given as an RDF graph, against the SHACL shapes of the review-signal ontology
// (mfssia-ehealth/ontology/review-signal-shapes.ttl). The shapes are read from the ontology folder, not copied
// into this repository. As in mfssia-ehealth/ontology/tests/validate.py, only the shapes are given to the
// validator, without the ontology and without inference.
public sealed class ShaclCheck
{
    public const string ShapesFile = "review-signal-shapes.ttl";

    private readonly ShapesGraph _shapes;

    public ShaclCheck(IGraph shapes) => _shapes = new ShapesGraph(shapes);

    // ontologyDir: the folder of review-signal-shapes.ttl; default: Ontology.DefaultDir().
    public static ShaclCheck Load(string? ontologyDir = null)
    {
        var shapes = new Graph();
        FileLoader.Load(shapes, Path.Combine(ontologyDir ?? Ontology.DefaultDir(), ShapesFile));
        return new ShaclCheck(shapes);
    }

    public ShaclResult Validate(IGraph signal)
    {
        var report = _shapes.Validate(signal);
        var messages = report.Results
            .Select(r => r.Message?.Value)
            .OfType<string>()
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        return new ShaclResult(report.Conforms, messages);
    }
}

// Conforms: no shape is violated. Messages: the distinct sh:message of the violations, sorted.
public sealed record ShaclResult(bool Conforms, IReadOnlyList<string> Messages);

public static class Ontology
{
    // The ontology folder: ONTOLOGY_DIR, or else mfssia-ehealth/ontology next to the repository folder (the
    // nearest folder above the current one that holds test-data), where the repositories sit side by side.
    public static string DefaultDir()
    {
        if (Environment.GetEnvironmentVariable("ONTOLOGY_DIR") is { Length: > 0 } dir) return dir;
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "test-data")))
                return Path.Combine(d.Parent!.FullName, "mfssia-ehealth", "ontology");
        throw new InvalidOperationException("No folder with test-data above the current one; set ONTOLOGY_DIR");
    }
}

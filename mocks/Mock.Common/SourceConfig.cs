namespace Mock.Common;

// Settings of one source mock. The source id is fixed by its project; the data file, the MFSSIA
// address and day 0 come from the environment.
public sealed record SourceConfig(string SourceId, string DataFile, string MfssiaUrl, DateOnly ReviewDate)
{
    public static SourceConfig Create(string sourceId, string defaultDataFile)
    {
        var reviewDate = Environment.GetEnvironmentVariable("REVIEW_DATE") is { Length: > 0 } d
            ? DateOnly.Parse(d)
            : DateOnly.FromDateTime(DateTime.UtcNow);

        return new SourceConfig(
            sourceId,
            Environment.GetEnvironmentVariable("DATA_FILE") is { Length: > 0 } f ? f : defaultDataFile,
            Environment.GetEnvironmentVariable("MFSSIA_URL") ?? "http://host.docker.internal:4000/api",
            reviewDate);
    }
}

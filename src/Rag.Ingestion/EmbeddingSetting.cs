namespace Rag.Ingestion;

public class EmbeddingSetting
{
    // required: binding fails with a clear error if these are missing from appsettings.json
    public required string BaseUrl { get; set; }
    public required string Model { get; set; }

    // default so a missing or misspelled key can't silently become 0
    public int BatchSize { get; set; } = 16;
}

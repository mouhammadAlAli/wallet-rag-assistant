using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenAI;
using Pgvector;
using Pgvector.Npgsql;
using Rag.Ingestion;
using System.ClientModel;
using System.Xml.Linq;

// ContentRootPath = the bin folder, where appsettings.json is copied.
// Without it, settings are looked up in whatever folder you run from.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

// Load user-secrets however the app is started (not only in Development),
// so the DB password is found even without the launch profile.
builder.Configuration.AddUserSecrets<Program>(optional: true);

// ---- Step 1: settings ----
var embeddingSetting = builder.Configuration.GetSection("Embeddings").Get<EmbeddingSetting>()
    ?? throw new InvalidOperationException("Embeddings section is missing");
var connectionString = builder.Configuration.GetConnectionString("Rag")
    ?? throw new InvalidOperationException("ConnectionStrings:Rag is missing");

var docsSetting = builder.Configuration["Ingestion:DocsPath"]
    ?? throw new InvalidOperationException("Ingestion:DocsPath is missing");

var db = new NpgsqlConnectionStringBuilder(connectionString);
Console.WriteLine($"Environment : {builder.Environment.EnvironmentName}");
Console.WriteLine($"Model       : {embeddingSetting.Model}");
Console.WriteLine($"Batch size  : {embeddingSetting.BatchSize}");
Console.WriteLine($"Database    : {db.Host}:{db.Port}/{db.Database}");
Console.WriteLine($"Has password: {!string.IsNullOrEmpty(db.Password)}"); // never print the password itself

// ---- Step 2: embedding generator ----
builder.Services.AddEmbeddingGenerator(sp =>
{
    var client = new OpenAIClient(
        new ApiKeyCredential("ollama"), // Ollama ignores the key, but the OpenAI client requires one
        new OpenAIClientOptions { Endpoint = new Uri(embeddingSetting.BaseUrl) });

    return client.GetEmbeddingClient(embeddingSetting.Model).AsIEmbeddingGenerator();
});

using var host = builder.Build();
var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

var test = await generator.GenerateAsync(["PocketNest test sentence"]);
Console.WriteLine($"Vector length: {test[0].Vector.Length}"); // expect 1024 for bge-m3

// ---- Step 3: find the docs ----
// DocsPath is relative to the repo root, so the result doesn't depend on where you run from.
var repoRoot = FindRepoRoot();
var docsPath = Path.Combine(repoRoot.FullName, docsSetting);
if (!Directory.Exists(docsPath))
    throw new DirectoryNotFoundException($"Docs folder not found: {docsPath}");

var files = Directory.GetFiles(docsPath, "*.md").Order().ToArray(); // stable order between runs
Console.WriteLine($"Docs folder : {docsPath}");
Console.WriteLine($"Found {files.Length} files");
// ---- Step 4: embed the chunks and store them in pgvector ----
// UseVector() teaches Npgsql how to send/receive the pgvector "vector" type.
var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
dataSourceBuilder.UseVector();
await using var dataSource = dataSourceBuilder.Build();

var chunker = new MarkdownChunker();
foreach (var file in files)
{
    var text = File.ReadAllText(file);
    var name = Path.GetFileName(file);
    var chunks = chunker.Split(name, text);

    // Embed in batches: one HTTP call per BatchSize chunks instead of one per chunk.
    // The heading is embedded with the content because it often carries meaning the paragraph doesn't.
    var vectors = new List<Vector>(chunks.Count);
    foreach (var batch in chunks.Chunk(embeddingSetting.BatchSize))
    {
        var inputs = batch.Select(c => $"{c.Source} / {c.Section}\n{c.Content}").ToList();
        var embeddings = await generator.GenerateAsync(inputs);
        vectors.AddRange(embeddings.Select(e => new Vector(e.Vector)));
    }

    // One transaction per file: delete its old rows, insert the new ones.
    // Re-running ingestion then replaces a document instead of duplicating it,
    // and a failure halfway leaves the previous version untouched.
    await using var conn = await dataSource.OpenConnectionAsync();
    await using var tx = await conn.BeginTransactionAsync();

    await using (var delete = new NpgsqlCommand("DELETE FROM chunks WHERE document_name = $1", conn, tx))
    {
        delete.Parameters.AddWithValue(name);
        await delete.ExecuteNonQueryAsync();
    }

    await using (var insert = new NpgsqlBatch(conn, tx))
    {
        for (var i = 0; i < chunks.Count; i++)
        {
            var cmd = new NpgsqlBatchCommand(
                "INSERT INTO chunks (document_name, section, content, embedding) VALUES ($1, $2, $3, $4)");
            cmd.Parameters.AddWithValue(chunks[i].Source);   // Chunk.Source -> document_name column
            cmd.Parameters.AddWithValue(chunks[i].Section);
            cmd.Parameters.AddWithValue(chunks[i].Content);
            cmd.Parameters.AddWithValue(vectors[i]);
            insert.BatchCommands.Add(cmd);
        }

        if (insert.BatchCommands.Count > 0)
            await insert.ExecuteNonQueryAsync(); // all inserts in one round trip
    }

    await tx.CommitAsync();
    Console.WriteLine($"{name}: {chunks.Count} chunks stored");
}

// ---- Step 5: verify ----
await using (var count = dataSource.CreateCommand(
    "SELECT document_name, count(*) FROM chunks GROUP BY document_name ORDER BY document_name"))
await using (var reader = await count.ExecuteReaderAsync())
{
    Console.WriteLine("Rows per document:");
    while (await reader.ReadAsync())
        Console.WriteLine($"  {reader.GetString(0)}: {reader.GetInt64(1)}");
}

// Smoke-test retrieval: <=> is cosine distance (0 = same direction), served by the HNSW index.
const string question = "What is the daily transfer limit?";
var questionVector = new Vector((await generator.GenerateAsync([question]))[0].Vector);
await using (var search = dataSource.CreateCommand(
    "SELECT document_name, section, embedding <=> $1 AS distance FROM chunks ORDER BY embedding <=> $1 LIMIT 3"))
{
    search.Parameters.AddWithValue(questionVector);
    await using var reader = await search.ExecuteReaderAsync();
    Console.WriteLine($"Top matches for \"{question}\":");
    while (await reader.ReadAsync())
        Console.WriteLine($"  {reader.GetDouble(2):F3}  {reader.GetString(0)} / {reader.GetString(1)}");
}

// Walks up from bin\Debug\net11.0 until it finds the folder that holds the solution file.
static DirectoryInfo FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RagDotnet.slnx")))
        dir = dir.Parent;

    return dir ?? throw new InvalidOperationException(
        $"Could not find RagDotnet.slnx above {AppContext.BaseDirectory}");
}

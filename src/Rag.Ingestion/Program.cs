using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenAI;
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
var chunker = new MarkdownChunker();
foreach (var file in files)
{
    var text = File.ReadAllText(file);
    var name = Path.GetFileName(file);
    var chunks = chunker.Split(name, text);
    Console.WriteLine($"{name}: {chunks.Count} chunks");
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

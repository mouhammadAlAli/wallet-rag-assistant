using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenAI;
using Pgvector;
using Pgvector.Npgsql;
using Rag.Answer;
using System.ClientModel;
using System.Text.Json;

// Windows console defaults to an old code page, so Arabic prints as ???.
Console.OutputEncoding = System.Text.Encoding.UTF8;

// Same setup as Rag.Ingestion: settings from the bin folder + user-secrets.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddUserSecrets<Program>(optional: true);

var config = builder.Configuration;
var connectionString = config.GetConnectionString("Rag")
    ?? throw new InvalidOperationException("ConnectionStrings:Rag is missing");
var topK = config.GetValue("Rag:TopK", 3);
var maxDistance = config.GetValue("Rag:MaxDistance", 0.6);

// Embeddings: local Ollama (bge-m3). Must be the same model used at ingestion.
builder.Services.AddEmbeddingGenerator(_ =>
    new OpenAIClient(new ApiKeyCredential("ollama"),
            new OpenAIClientOptions { Endpoint = new Uri(config["Embeddings:BaseUrl"]!) })
        .GetEmbeddingClient(config["Embeddings:Model"]!)
        .AsIEmbeddingGenerator());

// Chat: local Ollama by default. For Ollama Cloud, change BaseUrl/Model and put Chat:ApiKey in user-secrets.
builder.Services.AddChatClient(_ =>
    new OpenAIClient(new ApiKeyCredential(config["Chat:ApiKey"] ?? "ollama"), // local Ollama ignores the key; Ollama Cloud needs a real one in user-secrets
            new OpenAIClientOptions { Endpoint = new Uri(config["Chat:BaseUrl"]!) })
        .GetChatClient(config["Chat:Model"]!)
        .AsIChatClient());

using var host = builder.Build();
var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
var chat = host.Services.GetRequiredService<IChatClient>();

var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
dataSourceBuilder.UseVector();
await using var dataSource = dataSourceBuilder.Build();

// The 10 evaluation questions.
var questionsPath = Path.Combine(FindRepoRoot().FullName, "eval", "questions.json");
var questions = JsonSerializer.Deserialize<List<EvalQuestion>>(
    File.ReadAllText(questionsPath),
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

Console.WriteLine($"TopK={topK}  MaxDistance={maxDistance}  Model={config["Chat:Model"]}");

foreach (var q in questions)
{
    Console.WriteLine();
    Console.WriteLine($"Q{q.Id,2} [{q.ExpectedSource ?? "should say IDK"}] {q.Question}");
    try
    {
        var retrieved = await SearchAsync(q.Question);
        Console.WriteLine("  " + await AnswerAsync(q.Question, retrieved));
    }
    catch (NotImplementedException e)
    {
        Console.WriteLine($"  -- stopped here: {e.Message}");
    }
}

// ---- Retrieval (ready) ----
async Task<List<RetrievedChunk>> SearchAsync(string question)
{
    var vector = new Vector((await generator.GenerateAsync([question]))[0].Vector);
    await using var cmd = dataSource.CreateCommand(
        "SELECT document_name, section, content, embedding <=> $1 AS distance " +
        "FROM chunks ORDER BY embedding <=> $1 LIMIT $2");
    cmd.Parameters.AddWithValue(vector);
    cmd.Parameters.AddWithValue(topK);

    var result = new List<RetrievedChunk>();
    await using var reader = await cmd.ExecuteReaderAsync();
    while (await reader.ReadAsync())
        result.Add(new RetrievedChunk(
            reader.GetString(0),
            reader.IsDBNull(1) ? "" : reader.GetString(1),
            reader.GetString(2),
            reader.GetDouble(3)));
    return result;
}

// ---- Answer stage: calls your three TODOs in order ----
async Task<string> AnswerAsync(string question, List<RetrievedChunk> retrieved)
{
    var passed = AnswerSteps.ApplyGate(retrieved, maxDistance);                 // TODO 1
    foreach (var c in retrieved)
        Console.WriteLine($"    {c.Distance:F3} {(passed.Contains(c) ? "pass" : "drop")}  {c.Source} / {c.Section}");

    if (passed.Count == 0)
        return $"{AnswerSteps.IDontKnow}   (gate: nothing passed, model not called)";

    var messages = AnswerSteps.BuildMessages(question, passed);                 // TODO 2
    var response = await chat.GetResponseAsync(messages, new ChatOptions { Temperature = 0 });
    var answer = response.Text.Trim();

    if (!AnswerSteps.CitationsAreValid(answer, passed.Count))                  // TODO 3
        return $"{AnswerSteps.IDontKnow}   (rejected, model wrote: {answer})";

    return answer;
}

static DirectoryInfo FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RagDotnet.slnx")))
        dir = dir.Parent;
    return dir ?? throw new InvalidOperationException("Could not find RagDotnet.slnx");
}

record EvalQuestion(int Id, string Lang, string Question, string? ExpectedSource);

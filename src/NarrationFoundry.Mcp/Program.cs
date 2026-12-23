using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using NarrationFoundry.Core;
using NarrationFoundry.Core.Engine;
using NarrationFoundry.Mcp;

// MCP server over stdio: stdout carries the protocol, so all logging goes to stderr.
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Critical); // tool errors are reported to the client already

builder.Services.AddSingleton(new EngineService(new RuntimeManager()));
builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new Implementation { Name = "narration-foundry", Title = "Narration Foundry", Version = typeof(Program).Assembly.GetName().Version!.ToString(3) };
        o.ServerInstructions = """
            Edits Narration Foundry project files (.ttsproj): text-to-speech samples whose text carries
            regions with pronunciation and prosody properties, rendered on CPU with Kokoro-82M.
            Qwen voices (qwen:...) sound more natural but ignore phoneme-level and prosody controls
            (pronunciation, stress, pitch, rate...): fix their words with sayAs, and see get_guide.
            Call get_guide once for the property reference and phoneme key. Paths may be relative
            to the working directory. Samples are referenced by id or by name. Rendering starts the
            speech engine; the very first use installs a portable Python runtime and model, which
            can take several minutes.
            """ + "\n\n" + Guide.Properties;
    })
    .WithStdioServerTransport()
    .WithTools<ProjectTools>();

var app = builder.Build();
var engine = app.Services.GetRequiredService<EngineService>();
await app.RunAsync();
await engine.DisposeAsync(); // stops the Python worker if one was started

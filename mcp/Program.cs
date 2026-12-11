using ModelContextProtocol.Server;
using VoiceRecorder.Mcp;

var root = Environment.GetEnvironmentVariable("VOICE_RECORDER_SESSIONS_DIR")
    ?? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceRecorder", "Sesiones");
if (!Path.IsPathFullyQualified(root))
{
    Console.Error.WriteLine("VOICE_RECORDER_SESSIONS_DIR debe ser una ruta absoluta.");
    return 1;
}

var sessions = new SessionTools(root);
var options = new McpServerOptions
{
    ServerInfo = new() { Name = "voice-recorder", Version = typeof(SessionTools).Assembly.GetName().Version!.ToString() },
    ToolCollection =
    [
        McpServerTool.Create(sessions.Search),
        McpServerTool.Create(sessions.Read),
        McpServerTool.Create(sessions.FindFragments),
    ],
};
await using var server = McpServer.Create(new StdioServerTransport("voice-recorder"), options);
await server.RunAsync();
return 0;

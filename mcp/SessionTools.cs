using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using VoiceRecorder.Storage;
using VoiceRecorder.Core;

namespace VoiceRecorder.Mcp;

internal sealed class SessionTools(string root)
{
    private readonly object _gate = new();
    private FileSessionStore? _store;
    private string? _lastQuery;
    private Dictionary<string, (long Length, DateTime Modified)>? _lastFiles;
    private IReadOnlyList<SessionSummary> _lastResults = [];

    private IReadOnlyList<SessionSummary> SearchSessions(string? query)
    {
        lock (_gate)
        {
            if (!Directory.Exists(root))
            {
                _lastFiles = null;
                return [];
            }

            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var files = new DirectoryInfo(root).EnumerateFiles(FileSessionStore.SessionFileName, options)
                .ToDictionary(file => file.FullName, file => (file.Length, file.LastWriteTimeUtc));
            if (_lastFiles is not null && query == _lastQuery && files.Count == _lastFiles.Count
                && files.All(item => _lastFiles.TryGetValue(item.Key, out var stamp) && stamp == item.Value))
            {
                return _lastResults;
            }

            _lastResults = OpenStore()?.ListSessions(query) ?? [];
            _lastQuery = query;
            _lastFiles = files;
            return _lastResults;
        }
    }

    private FileSessionStore? OpenStore()
    {
        lock (_gate)
        {
            if (!Directory.Exists(root))
            {
                return null;
            }

            if (_store is null)
            {
                _store = new FileSessionStore(root);
            }
            else
            {
                _store.Refresh();
            }

            return _store;
        }
    }

    [McpServerTool(Name = "buscar_sesiones", ReadOnly = true)]
    [Description("Busca por título, etiquetas, notas o transcripción. Sin texto lista las sesiones recientes. desde empieza en cero y limite admite 1 a 100.")]
    public string Search(string? texto = null, int desde = 0, int limite = 20)
    {
        ValidatePage(desde, limite);
        var sessions = SearchSessions(texto);
        var items = sessions.Skip(desde).Take(limite).Select(s => new
        {
            id = s.Id,
            titulo = s.Title,
            fecha = s.StartedAt,
            segmentos = s.SegmentCount,
        });
        return Page(sessions.Count, desde, limite, items);
    }

    [McpServerTool(Name = "leer_transcripcion", ReadOnly = true)]
    [Description("Lee una sesión por id. Devuelve segmentos en orden de inicio, con hablante y tiempos en segundos de grabación activa. desde empieza en cero y limite admite 1 a 100.")]
    public string Read(long id, int desde = 0, int limite = 20)
    {
        ValidatePage(desde, limite);
        var session = OpenStore()?.GetSession(id) ?? throw new McpException("Sesión no encontrada.");
        var items = session.Segments.Skip(desde).Take(limite).Select(s => new
        {
            hablante = s.Speaker.ToString(),
            inicio = s.Start.TotalSeconds,
            fin = s.End.TotalSeconds,
            texto = s.Text,
        });
        return Page(session.Segments.Count, desde, limite, items);
    }

    [McpServerTool(Name = "buscar_fragmentos", ReadOnly = true)]
    [Description("Busca una frase literal en segmentos transcritos. Devuelve hablante, segundos e índice para leer contexto con leer_transcripcion. Sin id_sesion busca en toda la biblioteca.")]
    public string FindFragments(string texto, long? id_sesion = null, int desde = 0, int limite = 20)
    {
        ValidatePage(desde, limite);
        if (string.IsNullOrWhiteSpace(texto))
        {
            throw new McpException("Indica el texto que quieres buscar.");
        }

        var query = texto.Trim();
        var store = OpenStore();
        IEnumerable<long> ids = id_sesion is long id ? [id] : store?.ListSessions(query).Select(s => s.Id) ?? [];
        var items = new List<object>(limite);
        int total = 0;
        foreach (long sessionId in ids)
        {
            if (store?.GetSession(sessionId) is not { } data)
            {
                if (id_sesion.HasValue)
                {
                    throw new McpException("Sesión no encontrada.");
                }
                continue;
            }

            for (int index = 0; index < data.Segments.Count; index++)
            {
                var segment = data.Segments[index];
                if (!segment.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                {
                    continue;
                }

                if (total >= desde && items.Count < limite)
                {
                    items.Add(new
                    {
                        id_sesion = sessionId,
                        titulo = data.Session.Title,
                        indice = index,
                        hablante = segment.Speaker.ToString(),
                        inicio = segment.Start.TotalSeconds,
                        fin = segment.End.TotalSeconds,
                        texto = segment.Text
                    });
                }
                total++;
            }
        }
        return Page(total, desde, limite, items);
    }

    private static void ValidatePage(int desde, int limite)
    {
        if (desde < 0 || limite is < 1 or > 100)
        {
            throw new McpException("desde debe ser mayor o igual a cero y limite debe estar entre 1 y 100.");
        }
    }

    private static string Page<T>(int total, int desde, int limite, IEnumerable<T> elementos) =>
        JsonSerializer.Serialize(new
        {
            total,
            siguiente = total - desde > limite ? desde + limite : (int?)null,
            elementos,
        });
}

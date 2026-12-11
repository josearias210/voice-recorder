# Voice Recorder MCP

Servidor local de solo lectura para consultar desde un asistente las sesiones guardadas por Voice Recorder. Funciona con la aplicación cerrada y detecta las sesiones nuevas en la siguiente consulta.

| Herramienta | Uso | Resultado |
| --- | --- | --- |
| `buscar_sesiones(texto?, desde?, limite?)` | Busca en títulos, etiquetas, notas y transcripciones. Omite el texto para listar las sesiones recientes. | Identificador, título, fecha y número de segmentos, empezando por la sesión más reciente. |
| `leer_transcripcion(id, desde?, limite?)` | Lee los segmentos de la sesión seleccionada en orden cronológico. | Hablante, inicio y fin en segundos y texto de cada segmento. |

La herramienta `buscar_fragmentos(texto, id_sesion?, desde?, limite?)` busca una frase literal dentro de cada segmento, sin distinguir mayúsculas. Omite el identificador para consultar todas las sesiones. Devuelve sesión, título, índice del segmento, hablante, texto e inicio y fin en segundos. Usa `indice` como punto de partida en `leer_transcripcion` para recuperar contexto.

En las tres herramientas, `desde` es un índice que empieza en cero y `limite` admite de 1 a 100 elementos (20 por defecto). La respuesta incluye el total y `siguiente` para continuar, o `null` al terminar. Una sesión guardada sin transcribir tiene cero segmentos.

## Conectar un cliente

Desde la versión 1.9.0, el instalador y el ZIP portable incluyen `mcp/VoiceRecorder.Mcp.exe`. Abre **Ayuda** en la ventana principal y copia la ruta completa. En un cliente con configuración JSON, escapa las barras inversas como en el ejemplo inferior.

Si trabajas desde el código fuente, publica el ejecutable autónomo para Windows x64.

```powershell
dotnet publish mcp/VoiceRecorder.Mcp.csproj -c Release -r win-x64 --self-contained true -o artifacts/mcp
```

Configura tu cliente para iniciar el ejecutable por entrada y salida estándar (stdio). En clientes con configuración JSON compatible con `mcpServers`, sustituye la ruta por la del ejecutable publicado.

```json
{
  "mcpServers": {
    "voice-recorder": {
      "command": "C:\\ruta\\voice-recorder\\artifacts\\mcp\\VoiceRecorder.Mcp.exe"
    }
  }
}
```

El servidor consulta `%LOCALAPPDATA%\VoiceRecorder\Sesiones` del usuario que lo ejecuta. Para consultar otra biblioteca, configura la variable de entorno `VOICE_RECORDER_SESSIONS_DIR` en el proceso del servidor con la ruta absoluta de la carpeta. Si todavía no hay biblioteca, la búsqueda devuelve una lista vacía. El cliente recibe los datos devueltos por las herramientas que invoca.

Por ejemplo, pide «Busca las sesiones sobre facturación y muéstrame en qué minuto se acordó la fecha de entrega». El asistente puede buscar la sesión, obtener su identificador y leer los segmentos necesarios.

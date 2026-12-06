using System.Globalization;
using System.IO;
using VoiceRecorder.Audio;
using VoiceRecorder.Core;

namespace VoiceRecorder.App.Services;

internal static class RecordingRecovery
{
    internal const string MicSuffix = "-micro.wav";
    internal const string CallSuffix = "-llamada.wav";
    private const string Prefix = "grabacion-";
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";
    private const string LegacyStampFormat = "yyyyMMdd-HHmmss";

    internal static string RecordingName(DateTime startedAt) => Prefix + startedAt.ToString(StampFormat, CultureInfo.InvariantCulture);

    internal static string AudioNotes(IEnumerable<string> tracks) => string.Join(
        Environment.NewLine, tracks.Select(path => $"Audio ({(path.EndsWith(MicSuffix, StringComparison.OrdinalIgnoreCase) ? "micro" : "llamada")}): {path}"));

    internal static bool Attach(ISessionFileStore store, long sessionId, IReadOnlyList<string> paths)
    {
        var finalPaths = store.AttachFiles(sessionId, paths);
        var folder = store.GetSessionFolder(sessionId);
        return folder is not null && finalPaths.Count == paths.Count && finalPaths.All(path => File.Exists(path)
            && string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase));
    }

    internal static (int Recovered, int Pending) Restore(ISessionFileStore store, string audioDirectory)
    {
        if (!Directory.Exists(audioDirectory))
        {
            return (0, 0);
        }

        var recordings = Directory.EnumerateFiles(audioDirectory, Prefix + "*.wav", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        }).Select(path => (Path: path, StartedAt: ReadStartTime(path)))
            .Where(file => file.StartedAt is not null)
            .ToArray();
        if (recordings.Length == 0)
        {
            return (0, 0);
        }

        var sessions = store.ListSessions();
        var recovered = 0;
        var pending = 0;
        foreach (var recording in recordings.GroupBy(file => file.StartedAt!.Value))
        {
            try
            {
                var tracks = recording.Select(file => (file.Path, Duration: WavChunkWriter.RecoverDuration(file.Path)))
                    .Where(track => track.Duration > TimeSpan.Zero)
                    .ToArray();
                if (tracks.Length == 0)
                {
                    continue;
                }

                var originalPaths = tracks.Select(track => track.Path).ToArray();
                var existing = sessions.FirstOrDefault(session => originalPaths.Any(path => ReferencesTrack(session.Notes, path)));
                var id = existing?.Id ?? store.SaveSession(
                    $"Grabación recuperada {recording.Key:dd/MM HH:mm}", recording.Key, tracks.Max(track => track.Duration),
                    string.Empty, AudioNotes(originalPaths), []);
                if (Attach(store, id, originalPaths))
                {
                    recovered++;
                }
                else
                {
                    pending++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                pending++;
            }
        }

        return (recovered, pending);
    }

    private static DateTime? ReadStartTime(string path)
    {
        var name = Path.GetFileName(path);
        var suffix = name.EndsWith(MicSuffix, StringComparison.OrdinalIgnoreCase) ? MicSuffix : CallSuffix;
        if (name.Length <= Prefix.Length + suffix.Length || !name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var stamp = name[Prefix.Length..^suffix.Length];
        return DateTime.TryParseExact(stamp, [StampFormat, LegacyStampFormat], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var startedAt)
            ? startedAt : null;
    }

    private static bool ReferencesTrack(string notes, string path) =>
        notes.Split('\n', StringSplitOptions.TrimEntries).Contains(AudioNotes([path]), StringComparer.OrdinalIgnoreCase);
}

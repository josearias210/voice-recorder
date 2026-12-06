using VoiceRecorder.App.Services;
using VoiceRecorder.App.ViewModels;
using VoiceRecorder.Audio;
using VoiceRecorder.Storage;

namespace VoiceRecorder.Tests;

/// <summary>Localización de las grabaciones de una sesión para transcribirlas (o regenerarlas).</summary>
public sealed class MainViewModelRecordingsTests : IDisposable
{
    private readonly string _folder = Path.Join(Path.GetTempPath(), $"vr-rec-{Guid.NewGuid():N}");

    public MainViewModelRecordingsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void FindRecordings_Encuentra_Micro_Y_Llamada()
    {
        File.WriteAllBytes(Path.Join(_folder, "grabacion-20261123-100000-micro.wav"), []);
        File.WriteAllBytes(Path.Join(_folder, "grabacion-20261123-100000-llamada.wav"), []);
        File.WriteAllText(Path.Join(_folder, "session.json"), "{}");

        var (mic, call) = MainViewModel.FindRecordings(_folder);

        Assert.EndsWith(MainViewModel.MicSuffix, mic);
        Assert.EndsWith(MainViewModel.CallSuffix, call);
    }

    [Fact]
    public void FindRecordings_Sin_Audio_Devuelve_Nulos()
    {
        Assert.Equal((null, null), MainViewModel.FindRecordings(_folder));
        Assert.Equal((null, null), MainViewModel.FindRecordings(null));
        Assert.Equal((null, null), MainViewModel.FindRecordings(Path.Join(_folder, "no-existe")));
    }

    [Fact]
    public void Recupera_El_Wav_De_Un_Cierre_Inesperado_Y_Crea_Una_Sola_Sesion()
    {
        var store = new FileSessionStore(Path.Join(_folder, "Sesiones"));
        var audio = Path.Join(_folder, "audio");
        var path = Path.Join(audio, "grabacion-20261123-100000-micro.wav");
        WriteRecording(path);
        // Reproduce los campos de longitud que un cierre abrupto puede dejar sin finalizar.
        using (var stream = File.OpenWrite(path))
        using (var writer = new BinaryWriter(stream))
        {
            stream.Position = 4;
            writer.Write(0);
            stream.Position = stream.Length - 16000 * sizeof(short) - sizeof(uint);
            writer.Write(0);
        }

        Assert.Equal((1, 0), RecordingRecovery.Restore(store, audio));
        var session = Assert.Single(store.ListSessions());
        Assert.Equal(TimeSpan.FromSeconds(1), session.ActiveDuration);
        Assert.False(File.Exists(path));
        var (mic, call) = MainViewModel.FindRecordings(store.GetSessionFolder(session.Id));
        Assert.Null(call);
        using var wave = new NAudio.Wave.WaveFileReader(mic!);
        Assert.Equal(TimeSpan.FromSeconds(1), wave.TotalTime);
        Assert.Equal((0, 0), RecordingRecovery.Restore(store, audio));
        Assert.Single(store.ListSessions());
    }

    [Fact]
    public void Adjunta_El_Canal_Pendiente_Al_Reabrir_Conservando_La_Misma_Sesion()
    {
        var root = Path.Join(_folder, "Sesiones");
        var store = new FileSessionStore(root);
        var audio = Path.Join(_folder, "audio");
        var startedAt = new DateTime(2026, 11, 23, 10, 0, 0);
        var name = RecordingRecovery.RecordingName(startedAt);
        var mic = Path.Join(audio, name + MainViewModel.MicSuffix);
        var call = Path.Join(audio, name + MainViewModel.CallSuffix);
        WriteRecording(mic);
        WriteRecording(call);
        string[] tracks = [mic, call];
        var id = store.SaveSession("Llamada", startedAt, TimeSpan.FromSeconds(1), "", RecordingRecovery.AudioNotes(tracks), []);

        using (File.Open(call, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(RecordingRecovery.Attach(store, id, tracks));
            Assert.True(File.Exists(call));
            Assert.False(File.Exists(mic));
        }

        var reopened = new FileSessionStore(root);
        Assert.Equal((1, 0), RecordingRecovery.Restore(reopened, audio));
        Assert.Equal(id, Assert.Single(reopened.ListSessions()).Id);
        var (attachedMic, attachedCall) = MainViewModel.FindRecordings(reopened.GetSessionFolder(id));
        Assert.NotNull(attachedMic);
        Assert.NotNull(attachedCall);
    }

    private static void WriteRecording(string path)
    {
        using var writer = new WavChunkWriter(path);
        writer.WriteSamples(new float[16000]);
    }
}

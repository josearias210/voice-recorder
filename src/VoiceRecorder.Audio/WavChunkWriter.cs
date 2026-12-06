using NAudio.Wave;
using VoiceRecorder.Core;

namespace VoiceRecorder.Audio;

/// <summary>
/// Escribe bloques de audio ya normalizado (mono, <see cref="AudioConstants.TargetSampleRate"/>,
/// float [-1..1]) en un WAV PCM 16 bits, de forma incremental: pensado para
/// volcar la grabación a disco mientras se captura y finalizar la cabecera al
/// cerrar. No es thread-safe: cada instancia debe recibir bloques de un único
/// canal/hilo (el que emite su captura).
/// </summary>
public sealed class WavChunkWriter : IDisposable
{
    public const int BitsPerSample = 16;

    private readonly WaveFileWriter _writer;
    private long _sampleCount;

    public WavChunkWriter(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _writer = new WaveFileWriter(path, new WaveFormat(AudioConstants.TargetSampleRate, BitsPerSample, 1));
        FilePath = path;
    }

    /// <summary>Ruta del WAV en curso.</summary>
    public string FilePath { get; }

    /// <summary>Muestras (frames mono) escritas hasta el momento.</summary>
    public long SampleCount => _sampleCount;

    /// <summary>Duración escrita hasta el momento.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds((double)_sampleCount / AudioConstants.TargetSampleRate);

    public void WriteSamples(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        _writer.WriteSamples(samples.ToArray(), 0, samples.Length);
        _sampleCount += samples.Length;
    }

    /// <summary>Finalizes the header of a recording left open by an interrupted process.</summary>
    public static TimeSpan RecoverDuration(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        const int sampleBytes = BitsPerSample / 8;
        const int bytesPerSecond = AudioConstants.TargetSampleRate * sampleBytes;

        // Validate the PCM layout written by this class before modifying the two size fields.
        if (stream.Length < 44 || reader.ReadUInt32() != 0x46464952) // RIFF
        {
            return TimeSpan.Zero;
        }

        var riffSize = reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x45564157 || reader.ReadUInt32() != 0x20746d66) // WAVE, fmt
        {
            return TimeSpan.Zero;
        }

        var formatSize = reader.ReadUInt32();
        if (formatSize is not (16 or 18)
            || stream.Length < 28 + formatSize
            || reader.ReadUInt16() != 1 || reader.ReadUInt16() != 1
            || reader.ReadUInt32() != AudioConstants.TargetSampleRate || reader.ReadUInt32() != bytesPerSecond
            || reader.ReadUInt16() != sampleBytes || reader.ReadUInt16() != BitsPerSample)
        {
            return TimeSpan.Zero;
        }

        stream.Position = 20 + formatSize;
        if (reader.ReadUInt32() != 0x61746164) // data
        {
            return TimeSpan.Zero;
        }

        var dataSizePosition = stream.Position;
        var dataSize = reader.ReadUInt32();
        var available = stream.Length - stream.Position;
        var completeBytes = available - available % sampleBytes;
        var correctedLength = stream.Position + completeBytes;
        if (correctedLength - 8 > uint.MaxValue)
        {
            return TimeSpan.Zero;
        }

        if (dataSize != completeBytes || riffSize != correctedLength - 8 || available != completeBytes)
        {
            using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
            stream.SetLength(correctedLength);
            stream.Position = 4;
            writer.Write((uint)(correctedLength - 8));
            stream.Position = dataSizePosition;
            writer.Write((uint)completeBytes);
        }

        return TimeSpan.FromSeconds((double)completeBytes / bytesPerSecond);
    }

    public void Dispose() => _writer.Dispose();
}

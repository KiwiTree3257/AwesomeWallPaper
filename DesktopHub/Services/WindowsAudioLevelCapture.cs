using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DesktopHub.Services;

/// <summary>Captures the shared Windows output mix and publishes only RMS and frequency band values.</summary>
public sealed class WindowsAudioLevelCapture : IDisposable
{
    private static readonly double[] CenterFrequencies =
        [50, 70, 100, 140, 200, 280, 400, 560, 790, 1120, 1580, 2240, 3160, 4470, 6320, 8940];
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00AA00389B71");
    private readonly WasapiRecorder _capture;
    private readonly object _gate = new();
    private double _rms;
    private float[] _bands = new float[CenterFrequencies.Length];
    private bool _disposed;

    public WindowsAudioLevelCapture()
    {
        _capture = new WasapiRecorderBuilder().WithLoopbackCapture().Build();
        _capture.DataAvailable += (buffer, flags, _, _) => OnDataAvailable(buffer, flags);
        _capture.RecordingStopped += (_, e) => { if (e.Exception is not null) LastError = e.Exception.Message; };
        _capture.StartRecording();
    }

    public string? LastError { get; private set; }

    public UnityDesktopStatePacket Snapshot()
    {
        lock (_gate)
            return new UnityDesktopStatePacket
            {
                Type = "audio",
                AudioRms = (float)_rms,
                AudioBands = (float[])_bands.Clone(),
                Error = LastError
            };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _capture.StopRecording(); } catch { }
        _capture.Dispose();
    }

    private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags)
    {
        if ((flags & AudioClientBufferFlags.Silent) != 0)
        {
            lock (_gate)
            {
                _rms = 0;
                _bands = new float[CenterFrequencies.Length];
            }
            return;
        }
        var format = _capture.WaveFormat;
        var bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample is < 2 or > 4 || format.Channels < 1 || buffer.Length < bytesPerSample) return;

        var stride = bytesPerSample * format.Channels;
        var count = buffer.Length / stride;
        if (count == 0) return;
        var mono = new double[count];
        double sumSquares = 0;
        for (var i = 0; i < count; i++)
        {
            double value = 0;
            for (var channel = 0; channel < format.Channels; channel++)
                value += ReadSample(buffer, i * stride + channel * bytesPerSample, format);
            value /= format.Channels;
            mono[i] = value;
            sumSquares += value * value;
        }

        var rms = Math.Sqrt(sumSquares / count);
        var bands = CalculateBands(mono, format.SampleRate);
        lock (_gate)
        {
            _rms = Math.Clamp(rms, 0, 1);
            _bands = bands;
        }
    }

    private static double ReadSample(ReadOnlySpan<byte> data, int offset, WaveFormat format)
    {
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || format is WaveFormatExtensible extensible && extensible.SubFormat == IeeeFloatSubFormat;
        if (isFloat && format.BitsPerSample == 32)
            return Math.Clamp(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4))), -1f, 1f);
        return format.BitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)) / 32768d,
            24 => ReadInt24(data, offset) / 8388608d,
            32 => BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4)) / 2147483648d,
            _ => 0
        };
    }

    private static int ReadInt24(ReadOnlySpan<byte> data, int offset)
    {
        var value = data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16;
        return (value & 0x800000) == 0 ? value : value | unchecked((int)0xFF000000);
    }

    private static float[] CalculateBands(double[] samples, int sampleRate)
    {
        var bands = new float[CenterFrequencies.Length];
        if (sampleRate <= 0 || samples.Length < 8) return bands;
        for (var band = 0; band < CenterFrequencies.Length; band++)
        {
            var frequency = Math.Min(CenterFrequencies[band], sampleRate * 0.45);
            var coefficient = 2 * Math.Cos(2 * Math.PI * frequency / sampleRate);
            double previous = 0, previous2 = 0;
            foreach (var sample in samples)
            {
                var current = sample + coefficient * previous - previous2;
                previous2 = previous;
                previous = current;
            }
            var power = Math.Max(0, previous2 * previous2 + previous * previous - coefficient * previous * previous2);
            var magnitude = Math.Sqrt(power) * 2 / samples.Length;
            bands[band] = (float)Math.Clamp(magnitude * 3.5, 0, 1);
        }
        return bands;
    }
}

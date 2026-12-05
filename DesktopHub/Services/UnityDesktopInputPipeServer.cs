using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Channels;
using DesktopShell;

namespace DesktopHub.Services;

/// <summary>
/// Per-Unity-process, current-user-only outbound pointer event channel.
/// The Unity side can consume this protocol without referencing DesktopHub assemblies.
/// </summary>
public sealed class UnityDesktopInputPipeServer : IDisposable
{
    public const string PipeEnvironmentVariable = "AWESOMEWALLPAPER_UNITY_INPUT_PIPE";
    public const string ProtocolVersion = "1";

    private readonly Channel<string> _outbound = Channel.CreateBounded<string>(new BoundedChannelOptions(1024)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serverTask;
    private long _sequence;
    private long _dropped;
    private int _connected;
    private int _disposed;

    public UnityDesktopInputPipeServer()
    {
        PipeName = $"AwesomeWallpaper.DesktopInput.{Environment.ProcessId}.{Guid.NewGuid():N}";
        _serverTask = Task.Run(RunAsync);
    }

    public string PipeName { get; }
    public bool IsConnected => Volatile.Read(ref _connected) != 0;
    public long DroppedPackets => Interlocked.Read(ref _dropped);

    public bool TrySend(DesktopPointerInputEvent input, double normalizedX, double normalizedY)
    {
        if (!IsConnected || Volatile.Read(ref _disposed) != 0) return false;
        var seq = Interlocked.Increment(ref _sequence);
        var line = string.Join('|',
            ProtocolVersion,
            seq.ToString(CultureInfo.InvariantCulture),
            ((byte)input.Kind).ToString(CultureInfo.InvariantCulture),
            ((byte)input.Button).ToString(CultureInfo.InvariantCulture),
            normalizedX.ToString("R", CultureInfo.InvariantCulture),
            normalizedY.ToString("R", CultureInfo.InvariantCulture),
            input.Buttons.ToString(CultureInfo.InvariantCulture),
            input.WheelX.ToString(CultureInfo.InvariantCulture),
            input.WheelY.ToString(CultureInfo.InvariantCulture),
            input.Timestamp.ToString(CultureInfo.InvariantCulture));
        if (_outbound.Writer.TryWrite(line)) return true;
        Interlocked.Increment(ref _dropped);
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var wasConnected = Interlocked.Exchange(ref _connected, 0) != 0;
        _outbound.Writer.TryComplete();
        if (wasConnected)
        {
            try { _serverTask.Wait(TimeSpan.FromMilliseconds(100)); } catch { }
        }
        _stop.Cancel();
        try { _serverTask.Wait(TimeSpan.FromMilliseconds(300)); } catch { }
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.Out,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                Interlocked.Exchange(ref _connected, 1);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    AutoFlush = true
                };
                await foreach (var line in _outbound.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    await writer.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (IOException) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
            catch { }
            finally { Interlocked.Exchange(ref _connected, 0); }
        }
    }
}

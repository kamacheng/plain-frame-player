using System.IO.Pipes;
using System.Text;

namespace PlainFrame.Services;

/// <summary>
/// Single-instance lock using a local named Mutex + Named Pipe so opening files from
/// Windows Explorer wakes the existing Plain Frame window and plays immediately.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = "Local\\PlainFrame_SingleInstance_WinUI3";
    private const string PipeName = "PlainFrame_SingleInstance_Pipe_WinUI3";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public event Action<string[]>? FilesReceived;

    public bool TryAcquirePrimary()
    {
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            return false;
        }

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ListenLoop(_cts.Token));
        return true;
    }

    public static bool SendFilesToPrimary(string[] paths)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(450);
            string payload = string.Join('\n', paths);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);

                using var reader = new StreamReader(server, Encoding.UTF8);
                string text = await reader.ReadToEndAsync(ct);
                var files = text
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(p => File.Exists(p) || Directory.Exists(p))
                    .ToArray();
                FilesReceived?.Invoke(files);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
            _mutex = null;
        }
    }
}

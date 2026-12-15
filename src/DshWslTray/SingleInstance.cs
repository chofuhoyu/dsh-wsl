using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace DshWslTray;

internal sealed class SingleInstance : IDisposable
{
    private static readonly string Identity = BuildIdentity();

    public static string PipeName { get; } = "DshWslTray.Pipe." + Identity;
    public static string MutexName { get; } = @"Local\DshWslTray.Mutex." + Identity;

    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string> _onMessage;
    private readonly Task _listenTask;

    public SingleInstance(Action<string> onMessage)
    {
        _onMessage = onMessage;
        _listenTask = Task.Run(ListenAsync);
    }

    public static bool Send(string message)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                client.Connect(700);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(message);
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(150);
            }
        }
        return false;
    }

    private async Task ListenAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                var message = await reader.ReadLineAsync(_cts.Token);
                if (!string.IsNullOrWhiteSpace(message))
                {
                    try
                    {
                        _onMessage(message.Trim());
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("single-instance message handler failed: " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (IOException)
            {
                // The client disconnected early; accept the next one.
            }
            catch (Exception ex)
            {
                Log.Warn("single-instance pipe error: " + ex.Message);
            }
        }
    }

    private static string BuildIdentity()
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            var safe = new string(sid.Where(char.IsLetterOrDigit).ToArray());
            return safe.Length > 0 ? safe : "default";
        }
        catch
        {
            var safe = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
            return safe.Length > 0 ? safe : "default";
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _listenTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Cancellation is expected during shutdown.
        }
        _cts.Dispose();
    }
}

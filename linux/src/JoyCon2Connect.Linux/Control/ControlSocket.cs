using System.Net.Sockets;
using System.Text;

namespace JoyCon2Connect.Linux.Control;

/// <summary>Local control channel between « joycon2-connect &lt;commande&gt; » and the running service:
/// a Unix socket in $XDG_RUNTIME_DIR (only the user can reach it). One request per connection:
/// arguments separated by tabs, then a newline; the reply is an exit code line followed by text.</summary>
public static class ControlSocket
{
    public static string Path
    {
        get
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrEmpty(runtime) || !Directory.Exists(runtime))
                runtime = System.IO.Path.GetTempPath();
            return System.IO.Path.Combine(runtime, $"joycon2-connect-{Native.Libc.GetUid()}.sock");
        }
    }

    public sealed record Reply(int ExitCode, string Text);

    /// <summary>Null when no service is listening.</summary>
    public static async Task<Reply?> SendAsync(IReadOnlyList<string> args, int timeoutMs = 5000)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path)).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)); }
        catch (Exception e) when (e is SocketException or TimeoutException) { return null; }
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        var request = Encoding.UTF8.GetBytes(string.Join('\t', args) + "\n");
        await stream.WriteAsync(request);
        socket.Shutdown(SocketShutdown.Send);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        int newline = text.IndexOf('\n');
        if (newline < 0 || !int.TryParse(text[..newline], out int code)) return new Reply(1, text);
        return new Reply(code, text[(newline + 1)..]);
    }

    /// <summary>Accept loop of the service; each request is answered on the thread pool.</summary>
    public sealed class Server : IDisposable
    {
        private readonly Socket _socket;
        private readonly CancellationTokenSource _cts = new();
        private readonly string _path;

        private Server(Socket socket, string path)
        {
            _socket = socket;
            _path = path;
        }

        /// <summary>Fails if another instance already answers on the socket.</summary>
        public static async Task<Server?> TryStartAsync(Func<string[], Task<Reply>> handler)
        {
            var path = Path;
            if (File.Exists(path))
            {
                if (await SendAsync(["ping"], 1000) is not null) return null;
                File.Delete(path); // stale socket from a crashed instance
            }
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            socket.Listen(8);
            var server = new Server(socket, path);
            _ = server.AcceptLoop(handler);
            return server;
        }

        private async Task AcceptLoop(Func<string[], Task<Reply>> handler)
        {
            while (!_cts.IsCancellationRequested)
            {
                Socket client;
                try { client = await _socket.AcceptAsync(_cts.Token); }
                catch { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            await using var stream = new NetworkStream(client, ownsSocket: false);
                            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) ?? "";
                            var reply = await handler(line.Length == 0 ? [] : line.Split('\t'));
                            await stream.WriteAsync(Encoding.UTF8.GetBytes($"{reply.ExitCode}\n{reply.Text}"));
                        }
                        catch { /* client went away */ }
                    }
                });
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _socket.Dispose();
            try { File.Delete(_path); } catch { }
        }
    }
}

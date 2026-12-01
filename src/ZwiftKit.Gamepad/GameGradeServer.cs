using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ZwiftKit.Gamepad;

/// <summary>
/// Receives the road grade from the Trackmania plugin (plugin/ folder) over TCP on localhost.
///
/// Protocol: UTF-8 text lines, plugin → app:
///   hello tmzwift-grade 1    after connecting (ignored)
///   grade &lt;percent&gt;          e.g. "grade 3.25", '.' as decimal separator
///   nocar                    no car in view (menu, loading)
/// Unknown lines are ignored. Events are raised on thread-pool threads.
/// </summary>
public sealed class GameGradeServer : IDisposable
{
    public const int DefaultPort = 47821;

    TcpListener? _listener;
    CancellationTokenSource? _cts;
    int _clients;

    /// <summary>A valid grade line arrived (percent, clamped to ±100).</summary>
    public event EventHandler<double>? GradeReceived;

    /// <summary>The game says there's no car to read (menu, loading).</summary>
    public event EventHandler? NoCar;

    /// <summary>A plugin connected or disconnected (argument: is any plugin connected now).</summary>
    public event EventHandler<bool>? ConnectionChanged;

    public int Port { get; private set; }
    public bool IsListening => _listener is not null;
    public bool IsClientConnected => Volatile.Read(ref _clients) > 0;
    public double? LastGrade { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Starts listening on 127.0.0.1. Port 0 picks a free port (see <see cref="Port"/>).</summary>
    public bool Start(int port = DefaultPort)
    {
        Stop();
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Error = null;
        }
        catch (SocketException e)
        {
            Error = e.SocketErrorCode == SocketError.AddressAlreadyInUse ? $"Port {port} is already in use" : e.Message;
            return false;
        }
        _cts = new CancellationTokenSource();
        _ = AcceptLoopAsync(_listener, _cts.Token);
        return true;
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _listener?.Stop();
        _listener = null;
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            _ = HandleClientAsync(client, ct);
        }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        Interlocked.Increment(ref _clients);
        ConnectionChanged?.Invoke(this, true);
        try
        {
            using (client)
            using (var reader = new StreamReader(client.GetStream(), Encoding.UTF8))
            {
                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (line is null) break; // plugin closed the connection
                    ProcessLine(line);
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // connection dropped (game closed, plugin reloaded); it will reconnect
        }
        finally
        {
            Interlocked.Decrement(ref _clients);
            ConnectionChanged?.Invoke(this, IsClientConnected);
        }
    }

    /// <summary>Handles one protocol line. Public so it can be tested without sockets.</summary>
    public void ProcessLine(string line)
    {
        var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;
        switch (parts[0])
        {
            case "grade" when parts.Length == 2
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double grade)
                && double.IsFinite(grade):
                grade = Math.Clamp(grade, -100, 100);
                LastGrade = grade;
                GradeReceived?.Invoke(this, grade);
                break;
            case "nocar":
                LastGrade = null;
                NoCar?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    public void Dispose() => Stop();
}

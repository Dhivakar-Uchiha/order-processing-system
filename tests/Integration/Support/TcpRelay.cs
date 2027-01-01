using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace OrderProcessing.Tests.Integration.Support;

/// <summary>
/// Stands between the application and the database. Closed means: no connection. It can also lose the answer to one
/// commit, or break the connection right before one.
/// </summary>
public sealed class TcpRelay : IAsyncDisposable
{
    private enum Trick
    {
        None,
        LoseAnswer,
        BreakBefore,
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly HashSet<TcpClient> _open = [];
    private readonly string _host;
    private readonly int _port;
    private readonly Task _accepting;
    private bool _isClosed;
    private Trick _next;

    public TcpRelay(TestDatabase database)
    {
        var target = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        _host = target.Host!;
        _port = target.Port;
        _listener.Start();
        target.Host = "127.0.0.1";
        target.Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        ConnectionString = target.ConnectionString;
        _accepting = AcceptAsync();
    }

    /// <summary>The connection string of the database through this relay.</summary>
    public string ConnectionString { get; }

    /// <summary>Breaks all connections and lets none through any more.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _isClosed = true;
            BreakAll();
        }
    }

    public void Open()
    {
        lock (_lock)
        {
            _isClosed = false;
        }
    }

    /// <summary>The next message goes to the database, which carries it out. Its answer is thrown away and the connection breaks.</summary>
    public void LoseNextAnswer() => Set(Trick.LoseAnswer);

    /// <summary>The connection breaks before the next message reaches the database.</summary>
    public void BreakBeforeNextMessage() => Set(Trick.BreakBefore);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        lock (_lock)
        {
            BreakAll();
        }

        await _accepting;
        _stop.Dispose();
    }

    private void Set(Trick trick)
    {
        lock (_lock)
        {
            _next = trick;
        }
    }

    private Trick Take()
    {
        lock (_lock)
        {
            var trick = _next;
            _next = Trick.None;
            return trick;
        }
    }

    private void BreakAll()
    {
        foreach (var client in _open)
        {
            client.Close();
        }

        _open.Clear();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = RelayAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The test has ended.
        }
    }

    private async Task RelayAsync(TcpClient application)
    {
        using var database = new TcpClient { NoDelay = true };
        using (application)
        {
            application.NoDelay = true;
            lock (_lock)
            {
                if (_isClosed)
                {
                    return;
                }

                _open.Add(application);
                _open.Add(database);
            }

            try
            {
                await database.ConnectAsync(_host, _port);
                var losesAnswer = new StrongBox();
                var there = CopyAsync(application.GetStream(), database.GetStream(), () =>
                {
                    var trick = Take();
                    losesAnswer.Value |= trick == Trick.LoseAnswer;
                    return trick != Trick.BreakBefore;
                });
                var back = CopyAsync(database.GetStream(), application.GetStream(), () => !losesAnswer.Value);
                await Task.WhenAny(there, back);
            }
            catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // One side has gone. Both are closed below.
            }
            finally
            {
                lock (_lock)
                {
                    _open.Remove(application);
                    _open.Remove(database);
                }
            }
        }
    }

    private sealed class StrongBox
    {
        private volatile bool _value;

        public bool Value
        {
            get => _value;
            set => _value = value;
        }
    }

    /// <summary>Hands data on until one side ends, or until a part must not be handed on.</summary>
    private static async Task CopyAsync(NetworkStream from, NetworkStream to, Func<bool> mayPass)
    {
        try
        {
            var buffer = new byte[32_768];
            int length;
            while ((length = await from.ReadAsync(buffer)) > 0)
            {
                if (!mayPass())
                {
                    return;
                }

                await to.WriteAsync(buffer.AsMemory(0, length));
            }
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            // See above.
        }
    }
}

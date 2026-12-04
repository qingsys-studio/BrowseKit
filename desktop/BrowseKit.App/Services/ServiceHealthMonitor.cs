using System.Net;
using System.Net.Sockets;

namespace BrowseKit.App.Services;

internal readonly record struct ServiceHealthSnapshot(
    bool WebUiOnline,
    int WebUiPort,
    bool McpOnline,
    int McpPort,
    bool McpoOnline,
    int McpoPort,
    bool ChromeOnline,
    int ChromePort)
{
    public static ServiceHealthSnapshot Unknown { get; } = new(
        false,
        EndpointPorts.WebUi,
        false,
        EndpointPorts.Mcp,
        false,
        EndpointPorts.Mcpo,
        false,
        EndpointPorts.Chrome);
}

internal sealed class ServiceHealthMonitor : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly SynchronizationContext _ui;
    private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(3));
    private int _disposed;

    public ServiceHealthMonitor(SynchronizationContext ui)
    {
        _ui = ui;
    }

    public event EventHandler<ServiceHealthSnapshot>? Updated;

    public void Start()
    {
        _ = Task.Run(() => LoopAsync(_cancellation.Token));
    }

    public static async Task<ServiceHealthSnapshot> ProbeAsync(CancellationToken cancellationToken)
    {
        int webUiPort = EndpointPorts.WebUi;
        int mcpPort = EndpointPorts.Mcp;
        int mcpoPort = EndpointPorts.Mcpo;
        int chromePort = EndpointPorts.Chrome;
        bool[] online = await Task.WhenAll(
            ProbePortAsync(webUiPort, cancellationToken),
            ProbePortAsync(mcpPort, cancellationToken),
            ProbePortAsync(mcpoPort, cancellationToken),
            ProbePortAsync(chromePort, cancellationToken)).ConfigureAwait(false);
        return new ServiceHealthSnapshot(
            online[0],
            webUiPort,
            online[1],
            mcpPort,
            online[2],
            mcpoPort,
            online[3],
            chromePort);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _cancellation.Cancel();
        _timer.Dispose();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ServiceHealthSnapshot snapshot = await ProbeAsync(cancellationToken).ConfigureAwait(false);
                Post(snapshot);
                if (!await _timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Post(ServiceHealthSnapshot snapshot)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        _ui.Post(_ =>
        {
            if (Volatile.Read(ref _disposed) == 1)
            {
                return;
            }

            Updated?.Invoke(this, snapshot);
        }, null);
    }

    private static async Task<bool> ProbePortAsync(int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

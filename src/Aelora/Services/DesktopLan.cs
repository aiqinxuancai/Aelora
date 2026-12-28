using System.Net;
using System.Net.NetworkInformation;
using Aelora.Infrastructure;

namespace Aelora.Services;

public sealed record DesktopLanStatus(bool Enabled, string[] Urls, string? Warning);

/// <summary>Only the default desktop host owns these listeners. Explicit URLs and server deployments keep their own bindings.</summary>
public sealed class DesktopLan : IDisposable
{
    // Kestrel watches this section. Keep the loopback endpoint unchanged so a LAN change never restarts local requests.
    private sealed class Endpoints(string localUrl) : ConfigurationProvider, IConfigurationSource
    {
        private const string Local = "Kestrel:Endpoints:Local:Url";
        private int nextId;

        public IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            Data[Local] = localUrl;
            return this;
        }

        public void Replace(string[] urls, IEnumerable<string> listening)
        {
            // Kestrel remembers failed binds too. Give only new or failed addresses a fresh endpoint name on retry.
            var pending = urls.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [Local] = localUrl };
            foreach (var (key, url) in Data)
                if (url is not null && listening.Contains(url) && pending.Remove(url)) next[key] = url;
            if (pending.Count == 0 && next.Count == Data.Count) return;
            foreach (var url in pending) next[$"Kestrel:Endpoints:Lan{++nextId}:Url"] = url;
            Data = next;
            OnReload();
        }
    }

    public static void Configure(WebApplicationBuilder builder, string localUrl)
    {
        var endpoints = new Endpoints(localUrl);
        ((IConfigurationBuilder)builder.Configuration).Add(endpoints);
        builder.Services.AddSingleton(sp => new DesktopLan(sp.GetRequiredService<StateStore>(), endpoints, new Uri(localUrl).Port));
    }

    private readonly StateStore store;
    private readonly Endpoints endpoints;
    private readonly int port;
    private readonly object gate = new();
    private IEnumerable<string> listening = [];
    private string[] requested = [];
    private string? warning;
    private bool disposed;

    private DesktopLan(StateStore store, Endpoints endpoints, int port)
    {
        this.store = store;
        this.endpoints = endpoints;
        this.port = port;
    }

    public static bool IsPrivateIPv4(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public static bool IsLocal(IPAddress? remote) => remote is not null && IPAddress.IsLoopback(remote);

    public bool Allows(IPAddress? remote) => IsLocal(remote) ||
        (remote is not null && IsPrivateIPv4(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote) && Enabled);

    private bool Enabled => store.Query(s => s.DesktopLanAccess);

    public void Start(IEnumerable<string> addresses)
    {
        // Add LAN endpoints after local startup. A missing interface or a busy LAN port must not prevent the desktop opening.
        lock (gate)
        {
            listening = addresses;
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            Refresh();
        }
    }

    private void OnAddressChanged(object? sender, EventArgs e)
    {
        lock (gate)
            if (!disposed && Enabled) Refresh();
    }

    private void Refresh()
    {
        warning = null;
        string[] urls = [];
        if (Enabled)
        {
            try
            {
                urls = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Where(a => IsPrivateIPv4(a.Address))
                    .Select(a => $"http://{a.Address}:{port}").Distinct().Order().ToArray();
                if (urls.Length == 0) warning = "未找到可用的内网 IPv4 地址。连接 Wi-Fi 或有线网络后会自动更新。";
            }
            catch (NetworkInformationException)
            {
                warning = "暂时无法读取网卡信息，请检查网络连接后刷新。";
            }
        }
        endpoints.Replace(urls, listening);
        requested = urls;
    }

    public DesktopLanStatus Status()
    {
        lock (gate)
        {
            var active = requested.Intersect(listening, StringComparer.OrdinalIgnoreCase).ToArray();
            return new(Enabled, active, warning ?? (active.Length == requested.Length ? null :
                $"部分地址尚未开始监听。请刷新地址，若仍不可用，请检查端口 {port} 是否被其他程序占用。"));
        }
    }

    public async Task<DesktopLanStatus> RefreshAsync(bool? enabled = null)
    {
        lock (gate)
        {
            if (enabled is bool value && Enabled != value) store.Update(s => s.DesktopLanAccess = value);
            Refresh();
        }
        // Reload is asynchronous. Give new listeners time to bind before the UI reads the actual URLs.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            lock (gate)
                if (requested.All(listening.Contains)) break;
            await Task.Delay(50);
        }
        return Status();
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
    }
}

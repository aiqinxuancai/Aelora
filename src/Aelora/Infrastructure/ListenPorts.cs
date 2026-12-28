using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace Aelora.Infrastructure;

public static class ListenPorts
{
    public const string DesktopUrl = "http://localhost:8080";
    public const string DefaultUrls = "http://0.0.0.0:8080";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(300);

    public static bool InUse(Exception error) => error is AddressInUseException
        || error is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
        || error.InnerException is { } inner && InUse(inner);

    public static string Next(string urls) => string.Join(';', urls.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(address =>
    {
        // Keep wildcard bindings intact; Uri normalizes them only for parsing.
        var normalized = address.Replace("://*:", "://0.0.0.0:").Replace("://+:", "://0.0.0.0:");
        var uri = new Uri(normalized);
        if (uri.Scheme is not ("http" or "https") || uri.Port is <= 0 or >= 65535)
            throw new InvalidOperationException("监听端口无法继续递增：" + address);
        var next = new UriBuilder(uri) { Port = uri.Port + 1 }.Uri.GetLeftPart(UriPartial.Authority);
        if (address.Contains("://*:")) next = next.Replace("://0.0.0.0:", "://*:");
        if (address.Contains("://+:")) next = next.Replace("://0.0.0.0:", "://+:");
        return next;
    }));

    /// <summary>Ports of the addresses a browser on this machine reaches through localhost: wildcard, localhost and loopback hosts.</summary>
    public static IEnumerable<int> LoopbackPorts(string urls)
    {
        foreach (var address in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = address.Replace("://*:", "://0.0.0.0:").Replace("://+:", "://0.0.0.0:");
            if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) || uri.Port <= 0) continue;
            var host = uri.Host.Trim('[', ']');
            if (host is "0.0.0.0" or "::" or "localhost" or "::1" || host.StartsWith("127.", StringComparison.Ordinal)) yield return uri.Port;
        }
    }

    /// <summary>
    /// Advances past ports another program already listens on through loopback or every address. Binding the wildcard address
    /// can succeed beside a program bound only to 127.0.0.1 (Windows allows it), but localhost would then reach that program,
    /// so such ports are skipped before the host starts instead of relying on the bind to fail.
    /// </summary>
    public static (string Urls, int Skipped) SkipOccupied(string urls, int maxSkips, Func<int, bool>? occupied = null)
    {
        occupied ??= LoopbackInUse;
        var skipped = 0;
        while (skipped < maxSkips && LoopbackPorts(urls).Any(occupied))
        {
            urls = Next(urls);
            skipped++;
        }
        return (urls, skipped);
    }

    /// <summary>
    /// True when a program holds the port on a loopback address. Windows: an exclusive bind of 127.0.0.1 and ::1 fails beside any
    /// listener on that port, including wildcard ones, and for ports Windows reserves (Hyper-V, WSL), where Kestrel would fail
    /// with "access denied" rather than "in use". Elsewhere a refused loopback connection answers at once, and binding would also
    /// trip over the TIME_WAIT connections a restarted server leaves behind.
    /// </summary>
    public static bool LoopbackInUse(int port) => OperatingSystem.IsWindows()
        ? !CanBindExclusively(IPAddress.Loopback, port) || !CanBindExclusively(IPAddress.IPv6Loopback, port)
        : Task.WhenAll(Accepts(IPAddress.Loopback, port), Accepts(IPAddress.IPv6Loopback, port)).GetAwaiter().GetResult().Any(x => x);

    private static bool CanBindExclusively(IPAddress address, int port)
    {
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            socket.Bind(new IPEndPoint(address, port));
            return true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable or SocketError.ProtocolNotSupported)
        {
            return true; // No such loopback (IPv6 disabled), so nothing can listen there either.
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task<bool> Accepts(IPAddress address, int port)
    {
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var timeout = new CancellationTokenSource(ProbeTimeout);
            await socket.ConnectAsync(new IPEndPoint(address, port), timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}

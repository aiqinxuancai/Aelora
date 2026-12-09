using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Aelora.Infrastructure;
using Aelora.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

internal static class LocalAriaStartupTests
{
    private sealed class CapturingLogger(Action<string> capture) : ILogger<LocalAriaService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => capture(formatter(state, exception));
    }

    // Reuse the test apphost as a controllable child process with aria2's arguments.
    public static async Task RunEngine(string[] args)
    {
        var config = File.ReadAllLines(args.Single(a => a.StartsWith("--conf-path="))[12..])
            .Select(line => line.Split('=', 2)).ToDictionary(parts => parts[0], parts => parts[1]);
        var mode = File.ReadAllText(Path.Combine(Environment.CurrentDirectory, "startup-test-mode"));
        if (mode == "exit") { Environment.ExitCode = 23; return; }
        await Task.Delay(mode is "cancel" or "timeout" ? 30000 : 1200);
        using var listener = new TcpListener(IPAddress.Loopback, int.Parse(config["rpc-listen-port"]));
        listener.Start();
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            await reader.ReadLineAsync();
            var contentLength = 0;
            while (await reader.ReadLineAsync() is { Length: > 0 } header)
            {
                var separator = header.IndexOf(':');
                if (separator > 0 && header[..separator].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    contentLength = int.Parse(header[(separator + 1)..].Trim());
            }
            var content = new char[contentLength];
            await reader.ReadBlockAsync(content.AsMemory());
            var request = JsonNode.Parse(new string(content))!;
            if (request["params"]?[0]?.ToString() != "token:" + config["rpc-secret"])
                throw new InvalidOperationException("Readiness probe must authenticate");
            var method = request["method"]!.ToString();
            var result = method == "aria2.getVersion" ? "{\"version\":\"startup-fixture\"}" : "\"OK\"";
            var body = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"result\":" + result + "}");
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response);
            await stream.WriteAsync(body);
            if (method == "aria2.shutdown") return;
        }
    }

    public static async Task<int> Run()
    {
        foreach (var mode in new[] { "delay", "exit", "cancel", "timeout" })
        {
            var directory = Path.Combine(Path.GetTempPath(), "aelora-startup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(Path.Combine(directory, "startup-test-mode"), mode);
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AELORA_DATA_DIR"] = directory,
                    ["AELORA_LOCAL_ENABLED"] = "true"
                }).Build();
                var store = new StateStore(config);
                using var reservation = new TcpListener(IPAddress.Loopback, 0);
                reservation.Start();
                var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
                reservation.Stop();
                store.Update(s =>
                {
                    s.Settings.LocalRpcPort = port;
                    s.Settings.Aria2Executable = Path.Combine(AppContext.BaseDirectory,
                        "Aelora.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
                });
                var downloads = new SubscriptionDownloads(store, new AriaRpc(store, new HttpGateway(store)));
                var startupLog = new List<string>();
                using var service = new LocalAriaService(store, new CapturingLogger(startupLog.Add), downloads);
                using var cancellation = new CancellationTokenSource();
                if (mode == "cancel") cancellation.CancelAfter(500);
                var timer = Stopwatch.StartNew();
                try
                {
                    await service.StartAsync(cancellation.Token);
                    if (mode == "cancel") throw new Exception("Startup must propagate cancellation");
                }
                catch (OperationCanceledException) when (mode == "cancel") { }
                if (mode == "delay")
                {
                    if (!service.Running || service.Error != null || service.AppliedStartupOptions == null)
                        throw new Exception("Delayed engine failed: " + service.Error + "\n" + string.Join("\n", startupLog));
                    var rpc = new AriaRpc(store, new HttpGateway(store));
                    var version = await rpc.Call("getVersion", nodeId: "local");
                    if (version["version"]?.ToString() != "startup-fixture" || timer.ElapsedMilliseconds < 1200)
                        throw new Exception("Startup returned before RPC was ready");
                    await service.StopAsync(CancellationToken.None);
                }
                else
                {
                    if (service.Running || service.AppliedStartupOptions != null)
                        throw new Exception("Failed startup left an active process or applied settings");
                    if (mode == "exit" && service.Error?.Contains("23") != true)
                        throw new Exception("Early exit must report its exit code: " + service.Error);
                    if (mode == "timeout" && (service.Error?.Contains("15 秒") != true || timer.Elapsed.TotalSeconds > 25))
                        throw new Exception("Unresponsive engine must time out: " + service.Error);
                }
                Console.WriteLine("PASS local aria2 startup: " + mode);
            }
            finally { Directory.Delete(directory, true); }
        }
        return 4;
    }
}

using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using Xunit.Abstractions;

namespace DeviceProtocols.Tests;

/// <summary>
/// Runs the full generic interview (<see cref="ZWaveDriver.InterviewAllAsync"/>) on a real network. This writes to the
/// nodes: the lifeline association and, when it points elsewhere, the Wake Up destination (the interval is kept).
/// <para>
/// Skips unless CL_ZWAVE_TEST_INTERVIEW=1 and CL_ZWAVE_TEST_PORT are set. Sleeping nodes are interviewed when they wake
/// up, so the run lasts up to CL_ZWAVE_TEST_INTERVIEW_MINUTES (default 30). Progress goes to CL_ZWAVE_TEST_LOG (a file,
/// appended and flushed per line) and the results to the cache file CL_ZWAVE_TEST_CACHE, which is loaded first so a
/// later run resumes where the last one stopped. Keys as in <see cref="LiveDriverTests"/>. Keep the log and cache out
/// of the repository: they hold the home ID.
/// </para>
/// </summary>
public class LiveInterviewTests(ITestOutputHelper output)
{
    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    [Fact]
    public async Task Interviews_the_whole_network()
    {
        var port = Env("CL_ZWAVE_TEST_PORT");
        if (string.IsNullOrEmpty(port) || Env("CL_ZWAVE_TEST_INTERVIEW") != "1")
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT and CL_ZWAVE_TEST_INTERVIEW=1 not set; skipped.");
            return;
        }
        var minutes = double.Parse(Env("CL_ZWAVE_TEST_INTERVIEW_MINUTES") ?? "30", CultureInfo.InvariantCulture);
        var cachePath = Env("CL_ZWAVE_TEST_CACHE");
        using var log = new FileLogger(Env("CL_ZWAVE_TEST_LOG"), output);

        var keys = new Dictionary<SecurityClass, byte[]>();
        SecurityClass[] s2Classes = [SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated, SecurityClass.S2AccessControl];
        var s2List = (Env("CL_ZWAVE_TEST_S2_KEYS") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Min(s2List.Length, 3); i++) keys[s2Classes[i]] = Convert.FromHexString(s2List[i]);
        if (Env("CL_ZWAVE_TEST_S0_KEY") is { Length: > 0 } s0) keys[SecurityClass.S0Legacy] = Convert.FromHexString(s0);

        await using var host = new SerialApiHost(new SerialPortTransport(port), logger: log);
        (await host.StartAsync()).ThrowIfFailure();
        await using var driver = new ZWaveDriver(host, new ZWaveDriverOptions { NetworkKeys = keys }, log);
        (await driver.StartAsync()).ThrowIfFailure();
        log.Info($"=== interview run, nodes {string.Join(", ", driver.Identity!.AllNodeIds)}, up to {minutes} min");

        if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
        {
            var loaded = await driver.LoadCacheAsync(cachePath);
            log.Info(loaded.IsSuccess ? "cache loaded" : $"cache ignored: {loaded.Error!.Message}");
        }
        foreach (var id in driver.Identity.AllNodeIds) driver.GetOrAddNode(id);

        driver.NodeStatusChanged += (n, s) => log.Info($"node {n.Id}: {s}");
        driver.ValueChanged += e => log.Info($"node {e.Node.Id}: {e.Id} = {Show(e.Value)}");
        driver.ValueNotification += e => log.Info($"node {e.Node.Id}: event {e.Id} = {Show(e.Value)}");
        driver.NodeReady += n =>
        {
            log.Info($"node {n.Id}: READY");
            if (!string.IsNullOrEmpty(cachePath)) _ = driver.SaveCacheAsync(cachePath);
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(minutes));
        try
        {
            await driver.InterviewAllAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
        if (!string.IsNullOrEmpty(cachePath)) (await driver.SaveCacheAsync(cachePath)).ThrowIfFailure();

        log.Info("=== summary");
        foreach (var node in driver.Nodes.Values.Where(n => n.Id != driver.Context.OwnNodeId).OrderBy(n => n.Id))
        {
            var secure = node.HighestSecurityClass?.ToString() ?? "";
            log.Info($"node {node.Id}: stage {node.InterviewStage}, {node.Status}, {(node.IsSleeping ? "sleeping" : "awake")}, "
                + $"secure {(secure.Length == 0 ? "none" : secure)}, {node.Values.Count} values, {node.DeviceClass}");
            foreach (var (id, value) in node.Values.OrderBy(v => v.Key.ToString(), StringComparer.Ordinal))
                log.Info($"    {id} = {Show(value)}");
        }
    }

    private static string Show(object? v) => v switch
    {
        null => "null",
        byte[] b => Convert.ToHexString(b),
        System.Collections.IEnumerable e and not string => "[" + string.Join(", ", e.Cast<object?>().Select(Show)) + "]",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };

    private sealed class FileLogger(string? path, ITestOutputHelper output) : ILogger, IDisposable
    {
        private readonly StreamWriter? _file = path is null ? null : new StreamWriter(path, append: true) { AutoFlush = true };
        private readonly Lock _lock = new();

        private void Write(string level, string message)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
            lock (_lock)
            {
                _file?.WriteLine(line);
                try { output.WriteLine(line); } catch (InvalidOperationException) { }
            }
        }

        public void Trace(string message) { }
        public void Debug(string message) => Write("DBG", message);
        public void Info(string message) => Write("INF", message);
        public void Warning(string message) => Write("WRN", message);
        public void Error(string message, Exception? exception = null) => Write("ERR", message + (exception is null ? "" : " | " + exception));
        public void Critical(string message, Exception? exception = null) => Write("CRT", message + (exception is null ? "" : " | " + exception));
        public void Dispose() => _file?.Dispose();
    }
}

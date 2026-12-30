using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>
/// The command line of a module that runs an end device firmware instead of a controller. Get it from
/// <see cref="SerialApiHost.Cli"/>.
/// </summary>
/// <remarks>Ported from zwave-js <c>driver/EndDeviceCLI.ts</c>.</remarks>
public sealed partial class EndDeviceCli
{
    private readonly SerialApiHost _host;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile IReadOnlyDictionary<string, string> _commands = new Dictionary<string, string>();

    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9_]*)\s{2,}(.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex CommandLine();

    [GeneratedRegex(@"^\[[A-Z]\] ", RegexOptions.CultureInvariant)]
    private static partial Regex LogLevel();

    internal EndDeviceCli(SerialApiHost host) => _host = host;

    /// <summary>The commands the module knows, with their descriptions.</summary>
    public IReadOnlyDictionary<string, string> Commands => _commands;

    /// <summary>Runs a command and returns what it printed; null when it printed nothing in time.</summary>
    /// <param name="command">The command with its arguments.</param>
    /// <param name="cancellationToken">Stops waiting for the answer.</param>
    public async Task<Result<string?>> ExecuteCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        command = command.Trim();
        var name = command.Split((char[]?)null, 2)[0];
        if (!Commands.ContainsKey(name) || command.AsSpan().ContainsAny('\r', '\n'))
            return Error.Validation(DeviceProtocolsErrors.NotSupported, $"Unknown command \"{command}\".");
        var sent = await SendAsync(command, cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        if (sent.Value is not { } answer) return (string?)null;
        // The command is echoed first. Most answers start with the log level.
        if (answer.StartsWith(command + "\r\n", StringComparison.Ordinal)) answer = answer[(command.Length + 2)..];
        return LogLevel().Replace(answer.Trim(), "");
    }

    /// <summary>Asks the module which commands it knows.</summary>
    internal async Task<bool> DetectCommandsAsync(CancellationToken ct)
    {
        var help = await SendAsync("help", ct).ConfigureAwait(false);
        if (help.IsFailure || help.Value is not { } output) return false;
        _commands = ParseCommands(output);
        return true;
    }

    private async Task<Result<string?>> SendAsync(string command, CancellationToken ct)
    {
        try
        {
            await _lock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The operation was cancelled.");
        }
        try
        {
            using var chunks = _host.SubscribeCli();
            var written = await _host.WriteTextAsync(command + "\r\n", ct).ConfigureAwait(false);
            if (written.IsFailure) return written.Error!;
            return (await chunks.WaitAsync(c => c as CliMessageChunk, _host.Timeouts.Bootloader.CliAnswer, ct).ConfigureAwait(false))?.Text;
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The operation was cancelled.");
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static Dictionary<string, string> ParseCommands(string output)
    {
        var commands = new Dictionary<string, string>();
        string? last = null;
        foreach (var line in output.Trim().Split('\n'))
        {
            if (CommandLine().Match(line) is { Success: true } m)
            {
                last = m.Groups[1].Value;
                commands[last] = m.Groups[2].Value;
            }
            else if (last is not null && line.Trim() is { Length: > 0 } more)
            {
                // The description goes on; "[" starts the description of the arguments.
                commands[last] += more.StartsWith('[') ? " " + more : more;
            }
        }
        return commands;
    }
}

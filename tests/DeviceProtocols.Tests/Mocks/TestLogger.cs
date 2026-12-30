using CodeLogic.Core.Logging;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>Captures log lines so a failing test can show what the driver did.</summary>
internal sealed class TestLogger : ILogger
{
    private readonly List<string> _lines = [];

    public string All
    {
        get
        {
            lock (_lines) return string.Join('\n', _lines);
        }
    }

    public void Add(string line)
    {
        lock (_lines) _lines.Add(line);
    }

    public void Trace(string message) => Add("TRACE " + message);
    public void Debug(string message) => Add("DEBUG " + message);
    public void Info(string message) => Add("INFO " + message);
    public void Warning(string message) => Add("WARN " + message);
    public void Error(string message, Exception? exception = null) => Add("ERROR " + message + (exception is null ? "" : " | " + exception));
    public void Critical(string message, Exception? exception = null) => Add("CRIT " + message + (exception is null ? "" : " | " + exception));
}

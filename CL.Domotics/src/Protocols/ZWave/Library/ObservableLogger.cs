using CodeLogic.Core.Logging;

namespace CL.Domotics.Protocols.ZWave.Library;

/// <summary>A log line written by a controller, for live log views.</summary>
/// <param name="Time">When it was written.</param>
/// <param name="Controller">The controller's name.</param>
/// <param name="Level">Its level.</param>
/// <param name="Message">The text.</param>
/// <param name="Exception">The exception text, or null.</param>
public sealed record ZWaveLogEntry(DateTimeOffset Time, string Controller, LogLevel Level, string Message, string? Exception);

/// <summary>
/// Passes every line on to the inner logger and to <see cref="Written"/>. While something listens, all levels are
/// produced (also those the inner logger filters out), so a live view can show Debug lines.
/// </summary>
internal sealed class ObservableLogger(ILogger inner, string controller) : ILogger
{
    public event Action<ZWaveLogEntry>? Written;

    /// <summary>A second receiver (the library's event), used only while <see cref="ForwardActive"/> says so.</summary>
    public Action<ZWaveLogEntry>? Forward { get; set; }

    /// <summary>Whether <see cref="Forward"/> has listeners.</summary>
    public Func<bool>? ForwardActive { get; set; }

    private bool Listening => Written is not null || (Forward is not null && ForwardActive?.Invoke() == true);

    public void Trace(string message) => Write(LogLevel.Trace, message, null);
    public void Debug(string message) => Write(LogLevel.Debug, message, null);
    public void Info(string message) => Write(LogLevel.Info, message, null);
    public void Warning(string message) => Write(LogLevel.Warning, message, null);
    public void Error(string message, Exception? exception = null) => Write(LogLevel.Error, message, exception);
    public void Critical(string message, Exception? exception = null) => Write(LogLevel.Critical, message, exception);

    public bool IsEnabled(LogLevel level) => Listening || inner.IsEnabled(level);

    private void Write(LogLevel level, string message, Exception? exception)
    {
        if (inner.IsEnabled(level))
        {
            switch (level)
            {
                case LogLevel.Trace: inner.Trace(message); break;
                case LogLevel.Debug: inner.Debug(message); break;
                case LogLevel.Info: inner.Info(message); break;
                case LogLevel.Warning: inner.Warning(message); break;
                case LogLevel.Error: inner.Error(message, exception); break;
                default: inner.Critical(message, exception); break;
            }
        }
        if (Listening)
        {
            try
            {
                var entry = new ZWaveLogEntry(DateTimeOffset.Now, controller, level, message, exception?.ToString());
                Written?.Invoke(entry);
                if (ForwardActive?.Invoke() == true) Forward?.Invoke(entry);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A listener must never break logging.
            }
        }
    }
}

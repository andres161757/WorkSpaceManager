using Microsoft.Extensions.Logging;

namespace WorkSpaceManager.BookingService.IntegrationTests;

/// <summary>Logger que guarda los errores para mostrarlos en el mensaje del assert (el servicio los captura en try/catch).</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Errors { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            Errors.Add($"{formatter(state, exception)} :: {exception}");
        }
    }
}

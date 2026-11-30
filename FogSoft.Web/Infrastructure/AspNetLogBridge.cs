using log4net;

namespace FogSoft.Web.Infrastructure;

/// <summary>
/// Передаёт предупреждения и ошибки самого ASP.NET (необработанное исключение страницы Blazor, сбой Kestrel,
/// отказ запуска) в тот же лог, что пишет приложение. Без этого они остаются в консоли и журнале Windows,
/// и «в логе нет ERROR» ничего не значит. Уровень отбора задан в Program.cs; см. docs/LOGGING.md.
/// </summary>
public sealed class AspNetLogBridge : ILoggerProvider
{
	public ILogger CreateLogger(string categoryName) =>
		new Bridge(LogManager.GetLogger(typeof(AspNetLogBridge).Assembly, categoryName));

	public void Dispose()
	{
	}

	private sealed class Bridge(ILog log) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Warning and < LogLevel.None;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter)
		{
			if (!IsEnabled(logLevel))
				return;

			// Категория — полное имя класса ASP.NET: по ней отличить эти записи от записей приложения.
			string message = $"{log.Logger.Name}: {formatter(state, exception)}";
			if (logLevel == LogLevel.Warning)
				log.Warn(message, exception);
			else
				log.Error(message, exception);
		}
	}
}

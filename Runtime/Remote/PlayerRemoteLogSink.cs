#if DEVELOPMENT_BUILD && !UNITY_EDITOR
using System;
using System.Threading;

namespace DTech.Logging
{
	internal sealed class PlayerRemoteLogSink : InternalLoggerBase
	{
		public PlayerRemoteLogSink(string tag) : base(tag)
		{
		}

		public override bool IsEnabled(LogLevel logLevel)
		{
			if (!PlayerRemoteLogCapture.IsEnabled)
			{
				return false;
			}

			LoggerSettings settings = LoggerSettings.Instance;
			return settings != null && settings.IsEnabled(logLevel);
		}

		protected override void SendLog<TState>(LogLevel logLevel, Exception exception,
			string message, object[] args, string scopes)
		{
			try
			{
				Capture<TState>(logLevel, exception, FormatMessage(null, message, args), scopes);
			}
			catch (Exception)
			{
				// Formatting user supplied objects can throw. Do not recurse through the logging pipeline.
				PlayerRemoteLogCapture.ReportDropped();
			}
		}

		protected override void SendLog<TState>(LogLevel logLevel, Exception exception, string message, string scopes)
		{
			try
			{
				Capture<TState>(logLevel, exception, message, scopes);
			}
			catch (Exception)
			{
				PlayerRemoteLogCapture.ReportDropped();
			}
		}

		private void Capture<TState>(LogLevel level, Exception exception, string message, string scopes)
		{
			PlayerRemoteLogCapture.Capture(RemoteLogRecord.Capture(level, Tag, scopes,
				StateName<TState>.Value, message, exception?.ToString(), DateTime.Now,
				Thread.CurrentThread.ManagedThreadId));
		}
	}
}
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;

namespace DTech.Logging
{
	internal readonly struct RemoteLogRecord
	{
		public const int MaxTagChars = 256;
		public const int MaxScopeChars = 1024;
		public const int MaxStateChars = 256;
		public const int MaxMessageChars = 4096;
		public const int MaxExceptionChars = 4096;

		public readonly long Sequence;
		public readonly LogLevel Level;
		public readonly string Tag;
		public readonly string Scopes;
		public readonly string StateName;
		public readonly string Message;
		public readonly string Exception;
		public readonly DateTime Time;
		public readonly int ThreadId;
		public readonly bool Truncated;

		internal RemoteLogRecord(long sequence, LogLevel level, string tag, string scopes,
			string stateName, string message, string exception, DateTime time, int threadId, bool truncated)
		{
			Sequence = sequence;
			Level = level;
			Tag = tag;
			Scopes = scopes;
			StateName = stateName;
			Message = message;
			Exception = exception;
			Time = time;
			ThreadId = threadId;
			Truncated = truncated;
		}

		public static RemoteLogRecord Capture(LogLevel level, string tag, string scopes, string stateName,
			string message, string exception, DateTime time, int threadId)
		{
			bool truncated = false;
			return new RemoteLogRecord(0, level,
				Limit(tag, MaxTagChars, ref truncated),
				Limit(scopes, MaxScopeChars, ref truncated),
				Limit(stateName, MaxStateChars, ref truncated),
				Limit(message, MaxMessageChars, ref truncated),
				Limit(exception, MaxExceptionChars, ref truncated),
				time, threadId, truncated);
		}

		public RemoteLogRecord WithSequence(long sequence) =>
			new(sequence, Level, Tag, Scopes, StateName, Message, Exception, Time, ThreadId, Truncated);

		private static string Limit(string value, int max, ref bool truncated)
		{
			if (value == null || value.Length <= max)
			{
				return value ?? string.Empty;
			}

			truncated = true;
			const string suffix = " … [device log truncated]";
			int length = max - suffix.Length;
			if (char.IsHighSurrogate(value[length - 1]))
			{
				length--;
			}

			return value.Substring(0, length) + suffix;
		}
	}
}
#endif

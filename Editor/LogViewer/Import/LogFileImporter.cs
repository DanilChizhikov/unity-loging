using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DTech.Logging.Editor
{
	internal static class LogFileImporter
	{
		public const string DefaultFormat = "[DATE_TIME:HH:mm:ss.fff][LOG_LEVEL][LOG_SCOPE][LOG_TAG][LOG_STATE]";
		public static readonly DateTime TimeOnlyDate = new DateTime(1, 1, 2);
		internal const int MaxRecordCharacters = 1024 * 1024;
		private const int MaxRetainedCharacters = 8 * 1024 * 1024;
		private const int MaxRetainedEntries = 100000;

		private enum ParseStatus
		{
			Raw,
			Partial,
			Parsed
		}

		private sealed class PendingRecord
		{
			private readonly LogFileHeaderParser.Header _header;
			private readonly StringBuilder _message;
			private readonly StringBuilder _original;
			private string _lastEnding;
			public readonly ParseStatus Status;

			public PendingRecord(string line, string ending, LogFileHeaderParser.Header header, ParseStatus status)
			{
				_header = header;
				Status = status;
				_message = new StringBuilder(status == ParseStatus.Raw ? line : header.Message);
				_original = new StringBuilder(line);
				_lastEnding = ending;
			}

			public void Append(string line, string ending)
			{
				if ((long)_original.Length + _lastEnding.Length + line.Length > MaxRecordCharacters)
				{
					throw new InvalidDataException("A log record exceeds the supported 1 Mi-character limit.");
				}

				_message.Append(_lastEnding).Append(line);
				_original.Append(_lastEnding).Append(line);
				_lastEnding = ending;
			}

			public ImportedRecord Finish()
			{
				string original = _original.ToString() + _lastEnding;
				string message = _message.ToString();

				// The legacy writer appends exceptions as unmarked newlines. Keep their complete
				// text with the message rather than guessing where the exception starts.
				var entry = new LogEntry(_header.Level, _header.Tag, _header.Scope, _header.State,
					message, null, _header.Time, -1, -1);
				return new ImportedRecord(entry, original, Status);
			}
		}

		private readonly struct ImportedRecord
		{
			public readonly LogEntry Entry;
			public readonly string Original;
			public readonly ParseStatus Status;
			public int CharacterCount => Entry.Message.Length + Entry.Tag.Length + Entry.StateName.Length +
				Entry.Scopes.Length + Original.Length;

			public ImportedRecord(LogEntry entry, string original, ParseStatus status)
			{
				Entry = entry;
				Original = original;
				Status = status;
			}
		}

		public static Task<LogFileImportResult> ImportAsync(string path, string configuredFormat, int maxEntries,
			CancellationToken cancellationToken, bool forceRaw = false)
		{
			return Task.Run(() => Import(path, configuredFormat, maxEntries, cancellationToken, forceRaw), cancellationToken);
		}

		private static LogFileImportResult Import(string path, string configuredFormat, int maxEntries,
			CancellationToken cancellationToken, bool forceRaw)
		{
			if (maxEntries <= 0)
			{
				throw new ArgumentOutOfRangeException(nameof(maxEntries));
			}

			cancellationToken.ThrowIfCancellationRequested();
			int capacity = Math.Min(maxEntries, MaxRetainedEntries);
			var retained = new Queue<ImportedRecord>(Math.Min(capacity, 1024));
			int retainedCharacters = 0;
			long totalRecords = 0;
			var fallback = forceRaw ? null : LogFileHeaderParser.Create(DefaultFormat);
			var configured = forceRaw || string.Equals(configuredFormat, DefaultFormat, StringComparison.Ordinal)
				? null
				: LogFileHeaderParser.Create(configuredFormat);
			bool usedConfigured = false;
			bool usedDefault = false;

			void Complete(PendingRecord record)
			{
				if (record == null)
				{
					return;
				}

				cancellationToken.ThrowIfCancellationRequested();
				var imported = record.Finish();
				totalRecords++;
				while (retained.Count >= capacity ||
					(retained.Count > 0 && retainedCharacters + imported.CharacterCount > MaxRetainedCharacters))
				{
					retainedCharacters -= retained.Dequeue().CharacterCount;
				}

				retained.Enqueue(imported);
				retainedCharacters += imported.CharacterCount;
			}

			try
			{
				using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
					8192, FileOptions.SequentialScan);
				// Read only the initial byte length so an actively appended log cannot make import unbounded.
				using var snapshot = new LogFileSnapshotStream(file);
				Encoding encoding = ReadEncoding(snapshot);
				using var reader = new StrictLogFileTextReader(snapshot, encoding);
				var lines = new BoundedLogFileLineReader(reader, MaxRecordCharacters);
				PendingRecord pending = null;
				while (lines.ReadLine(cancellationToken, out string line, out string ending))
				{
					cancellationToken.ThrowIfCancellationRequested();
					LogFileHeaderParser.Header currentHeader = default;
					LogFileHeaderParser.Header defaultHeader = default;
					bool parsedCurrent = configured != null && configured.TryParse(line, out currentHeader);
					bool parsedDefault = fallback != null && fallback.TryParse(line, out defaultHeader);
					usedConfigured |= parsedCurrent;
					usedDefault |= parsedDefault;

					if (parsedCurrent || parsedDefault)
					{
						// Files can predate the currently configured template. When both interpretations
						// fit but disagree, preserve the source line and only retain agreed mandatory values.
						var header = parsedCurrent && parsedDefault
							? ReconcileHeaders(line, currentHeader, defaultHeader)
							: parsedCurrent ? currentHeader : defaultHeader;
						Complete(pending);
						pending = new PendingRecord(line, ending, header,
							header.IsPartial ? ParseStatus.Partial : ParseStatus.Parsed);
					}
					else if (pending != null && pending.Status != ParseStatus.Raw && !LooksLikeHeader(line))
					{
						pending.Append(line, ending);
					}
					else
					{
						Complete(pending);
						pending = new PendingRecord(line, ending, default, ParseStatus.Raw);
					}
				}

				Complete(pending);
			}
			catch (DecoderFallbackException exception)
			{
				throw new InvalidDataException("The log contains invalid text encoding. Use UTF-8 or BOM-marked UTF-16/32.",
					exception);
			}

			cancellationToken.ThrowIfCancellationRequested();
			int parsedCount = 0;
			int partialCount = 0;
			int rawCount = 0;
			var entries = new List<LogEntry>(retained.Count);
			var originals = new List<string>(retained.Count);
			foreach (ImportedRecord record in retained)
			{
				cancellationToken.ThrowIfCancellationRequested();
				entries.Add(record.Entry);
				originals.Add(record.Original);
				switch (record.Status)
				{
					case ParseStatus.Parsed: parsedCount++; break;
					case ParseStatus.Partial: partialCount++; break;
					default: rawCount++; break;
				}
			}

			string description = usedConfigured && usedDefault ? "Configured and default format"
				: usedConfigured ? "Configured format" : usedDefault ? "Default format" : "Raw text";
			return new LogFileImportResult(entries, originals, parsedCount, partialCount, rawCount, totalRecords,
				description);
		}

		private static LogFileHeaderParser.Header ReconcileHeaders(string line,
			LogFileHeaderParser.Header current, LogFileHeaderParser.Header legacy)
		{
			if (current.Level == legacy.Level && current.Time == legacy.Time &&
				string.Equals(current.Tag, legacy.Tag, StringComparison.Ordinal) &&
				string.Equals(current.Scope, legacy.Scope, StringComparison.Ordinal) &&
				string.Equals(current.State, legacy.State, StringComparison.Ordinal) &&
				string.Equals(current.Message, legacy.Message, StringComparison.Ordinal) &&
				current.IsPartial == legacy.IsPartial)
			{
				return current;
			}

			LogLevel level = current.Level == legacy.Level ? current.Level : LogLevel.None;
			DateTime time = current.Time == legacy.Time ? current.Time : default;
			return new LogFileHeaderParser.Header(level, time, null, null, null, line, true);
		}

		private static bool LooksLikeHeader(string line)
		{
			// Do not silently attach an unrecognized bracketed log header to a preceding structured record.
			return line.Length > 0 && line[0] == '[';
		}

		private static Encoding ReadEncoding(LogFileSnapshotStream stream)
		{
			var prefix = new byte[4];
			int count = 0;
			while (count < prefix.Length)
			{
				int read = stream.Read(prefix, count, prefix.Length - count);
				if (read == 0)
				{
					break;
				}

				count += read;
			}
			int bomLength = 0;
			Encoding encoding = new UTF8Encoding(false, true);
			if (count >= 4 && prefix[0] == 0xff && prefix[1] == 0xfe && prefix[2] == 0 && prefix[3] == 0)
			{
				bomLength = 4;
				encoding = new UTF32Encoding(false, false, true);
			}
			else if (count >= 4 && prefix[0] == 0 && prefix[1] == 0 && prefix[2] == 0xfe && prefix[3] == 0xff)
			{
				bomLength = 4;
				encoding = new UTF32Encoding(true, false, true);
			}
			else if (count >= 3 && prefix[0] == 0xef && prefix[1] == 0xbb && prefix[2] == 0xbf)
			{
				bomLength = 3;
			}
			else if (count >= 2 && prefix[0] == 0xff && prefix[1] == 0xfe)
			{
				bomLength = 2;
				encoding = new UnicodeEncoding(false, false, true);
			}
			else if (count >= 2 && prefix[0] == 0xfe && prefix[1] == 0xff)
			{
				bomLength = 2;
				encoding = new UnicodeEncoding(true, false, true);
			}

			stream.Position = bomLength;
			return encoding;
		}
	}
}

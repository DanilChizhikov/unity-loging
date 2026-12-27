using System.Collections.Generic;

namespace DTech.Logging.Editor
{
	internal sealed class LogFileImportResult
	{
		public IReadOnlyList<LogEntry> Entries { get; }
		public IReadOnlyList<string> OriginalRecords { get; }
		public int ParsedCount { get; }
		public int PartialCount { get; }
		public int RawCount { get; }
		public long TotalRecords { get; }
		public long OmittedCount => TotalRecords - Entries.Count;
		public string FormatDescription { get; }

		internal LogFileImportResult(List<LogEntry> entries, List<string> originalRecords, int parsedCount,
			int partialCount, int rawCount, long totalRecords, string formatDescription)
		{
			Entries = entries.AsReadOnly();
			OriginalRecords = originalRecords.AsReadOnly();
			ParsedCount = parsedCount;
			PartialCount = partialCount;
			RawCount = rawCount;
			TotalRecords = totalRecords;
			FormatDescription = formatDescription;
		}
	}
}

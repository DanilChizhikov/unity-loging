using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace DTech.Logging.Editor.Tests
{
	internal sealed class LogFileImporterTests
	{
		private string _directory;
		private string _path;

		[SetUp]
		public void SetUp()
		{
			_directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_directory);
			_path = Path.Combine(_directory, "example.log");
		}

		[TearDown]
		public void TearDown()
		{
			Directory.Delete(_directory, true);
		}

		[Test]
		public void LegacyDefault_PreservesAmbiguousMetadataWithoutGuessing()
		{
			const string original = "[01:02:03.456][INFO][Network] hello\n";
			LogFileImportResult result = Import(original);
			Assert.That(result.Entries.Count, Is.EqualTo(1));
			LogEntry entry = result.Entries[0];
			Assert.That(entry.Level, Is.EqualTo(LogLevel.Information));
			Assert.That(entry.Tag, Is.Empty);
			Assert.That(entry.StateName, Is.Empty);
			Assert.That(entry.Message, Is.EqualTo(original.TrimEnd('\n')));
			Assert.That(entry.Time, Is.EqualTo(LogFileImporter.TimeOnlyDate.Add(new TimeSpan(0, 1, 2, 3, 456))));
			Assert.That(entry.ThreadId, Is.EqualTo(-1));
			Assert.That(entry.Frame, Is.EqualTo(-1));
			Assert.That(result.PartialCount, Is.EqualTo(1));
			Assert.That(result.OriginalRecords[0], Is.EqualTo(original));
		}

		[Test]
		public void LegacyDefault_ReadsCompleteHeaderAndMultilineException()
		{
			const string original = "[00:00:00.000][ERROR][Scope > Login][Network][Running] failure\r\n" +
				"System.InvalidOperationException: failure\n  at Test.Method()\r\n";
			LogFileImportResult result = Import(original);
			Assert.That(result.ParsedCount, Is.EqualTo(1));
			LogEntry entry = result.Entries.Single();
			Assert.That(entry.Level, Is.EqualTo(LogLevel.Error));
			Assert.That(entry.Time, Is.EqualTo(LogFileImporter.TimeOnlyDate));
			Assert.That(entry.Tag, Is.EqualTo("Network"));
			Assert.That(entry.Scopes, Is.EqualTo("Scope > Login"));
			Assert.That(entry.StateName, Is.EqualTo("Running"));
			Assert.That(entry.Message, Is.EqualTo("failure\r\nSystem.InvalidOperationException: failure\n  at Test.Method()"));
			Assert.That(entry.Exception, Is.Null);
			Assert.That(result.OriginalRecords.Single(), Is.EqualTo(original));
		}

		[Test]
		public void ConfiguredFormat_ReadsKnownTagAndCompleteDate()
		{
			const string format = "[LOG_LEVEL][DATE_TIME:yyyy-MM-dd HH:mm:ss.fff][LOG_TAG]";
			const string original = "[DEBUG][2026-12-27 10:35:01.123][Sample] log";
			LogFileImportResult result = Import(original, format);
			LogEntry entry = result.Entries.Single();
			Assert.That(entry.Level, Is.EqualTo(LogLevel.Debug));
			Assert.That(entry.Tag, Is.EqualTo("Sample"));
			Assert.That(entry.Time, Is.EqualTo(new DateTime(2026, 12, 27, 10, 35, 1, 123)));
			Assert.That(entry.Message, Is.EqualTo("log"));
			Assert.That(result.ParsedCount, Is.EqualTo(1));
			Assert.That(result.FormatDescription, Is.EqualTo("Configured format"));
		}

		[Test]
		public void ConfiguredAndLegacyConflict_RetainsOnlyAgreedMandatoryFields()
		{
			const string format = "[DATE_TIME:HH:mm:ss.fff][LOG_LEVEL][LOG_SCOPE][LOG_STATE][LOG_TAG]";
			const string original = "[01:02:03.456][INFO][Scope > Login][Network][Running] message";
			LogFileImportResult result = Import(original, format);
			LogEntry entry = result.Entries.Single();
			Assert.That(result.PartialCount, Is.EqualTo(1));
			Assert.That(entry.Level, Is.EqualTo(LogLevel.Information));
			Assert.That(entry.Time, Is.EqualTo(LogFileImporter.TimeOnlyDate.Add(new TimeSpan(0, 1, 2, 3, 456))));
			Assert.That(entry.Tag, Is.Empty);
			Assert.That(entry.StateName, Is.Empty);
			Assert.That(entry.Scopes, Is.Empty);
			Assert.That(entry.Message, Is.EqualTo(original));
			Assert.That(result.OriginalRecords.Single(), Is.EqualTo(original));
		}

		[Test]
		public void ConfiguredExactAndAmbiguousLegacy_DoNotGuessTag()
		{
			const string format = "[DATE_TIME:HH:mm:ss.fff][LOG_LEVEL][LOG_TAG]";
			const string original = "[01:02:03.456][INFO][Network] message";
			LogFileImportResult result = Import(original, format);
			Assert.That(result.PartialCount, Is.EqualTo(1));
			Assert.That(result.Entries.Single().Tag, Is.Empty);
			Assert.That(result.Entries.Single().Message, Is.EqualTo(original));
			Assert.That(result.FormatDescription, Is.EqualTo("Configured and default format"));
		}

		[Test]
		public void ConfiguredAndLegacyAgree_RetainsMetadata()
		{
			const string format = "[DATE_TIME:HH:mm:ss.fff][LOG_LEVEL][LOG_SCOPE][LOG_STATE][LOG_TAG]";
			const string original = "[01:02:03.456][INFO][Scope > Login][Network][Network] message";
			LogFileImportResult result = Import(original, format);
			Assert.That(result.ParsedCount, Is.EqualTo(1));
			Assert.That(result.Entries.Single().Tag, Is.EqualTo("Network"));
			Assert.That(result.Entries.Single().StateName, Is.EqualTo("Network"));
			Assert.That(result.Entries.Single().Message, Is.EqualTo("message"));
		}

		[Test]
		public void DefaultFallback_RecognizesLegacyWithoutInventingDate()
		{
			LogFileImportResult result = Import("[10:00:00.001][WARN] issue", "[LOG_LEVEL][LOG_TAG]");
			LogEntry entry = result.Entries.Single();
			Assert.That(entry.Level, Is.EqualTo(LogLevel.Warning));
			Assert.That(entry.Time.Date, Is.EqualTo(LogFileImporter.TimeOnlyDate));
			Assert.That(result.FormatDescription, Is.EqualTo("Default format"));
		}

		[Test]
		public void UnsupportedFormat_ImportsRawAndPreservesBlankLines()
		{
			const string original = "a\r\n\r\n[b] custom line\nlast line\r";
			LogFileImportResult result = Import(original, "prefix LOG_LEVEL: LOG_TAG");
			Assert.That(result.RawCount, Is.EqualTo(4));
			Assert.That(result.Entries.Select(entry => entry.Level), Is.All.EqualTo(LogLevel.None));
			Assert.That(result.Entries.Select(entry => entry.Time), Is.All.EqualTo(DateTime.MinValue));
			Assert.That(string.Concat(result.OriginalRecords), Is.EqualTo(original));
			Assert.That(result.FormatDescription, Is.EqualTo("Raw text"));
		}

		[Test]
		public void MalformedHeaders_DoNotSilentlyDiscardOriginalContent()
		{
			const string original = "[12:00:00.001][INFO] first\n[invalid][INFO] malformed\n" +
				"[12:00:00.002][ERROR][nested[ bracket] broken";
			LogFileImportResult result = Import(original);
			Assert.That(result.TotalRecords, Is.EqualTo(3));
			Assert.That(result.ParsedCount, Is.EqualTo(1));
			Assert.That(result.RawCount, Is.EqualTo(1));
			Assert.That(result.PartialCount, Is.EqualTo(1));
			Assert.That(string.Concat(result.OriginalRecords), Is.EqualTo(original));
		}

		[Test]
		public void Tail_IsBoundedAndChronological()
		{
			const string original = "line 1\nline 2\nline 3\nline 4";
			LogFileImportResult result = Import(original, null, 2);
			Assert.That(result.TotalRecords, Is.EqualTo(4));
			Assert.That(result.OmittedCount, Is.EqualTo(2));
			Assert.That(result.RawCount, Is.EqualTo(2));
			Assert.That(result.Entries.Select(entry => entry.Message), Is.EqualTo(new[] { "line 3", "line 4" }));
			Assert.That(result.OriginalRecords, Is.EqualTo(new[] { "line 3\n", "line 4" }));
			Assert.That(File.ReadAllText(_path), Is.EqualTo(original));
		}

		[Test]
		public void Tail_RespectsCharacterBudget()
		{
			string line = new string('x', LogFileImporter.MaxRecordCharacters);
			string original = string.Concat(Enumerable.Repeat(line + "\n", 6));
			LogFileImportResult result = Import(original, null, 20);
			Assert.That(result.TotalRecords, Is.EqualTo(6));
			Assert.That(result.OmittedCount, Is.GreaterThan(0));
			Assert.That(result.Entries.Last().Message, Is.EqualTo(line));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void OversizeText_IsReportedRatherThanTruncated(bool multiline)
		{
			string content = multiline
				? "[00:00:00.000][INFO] " + new string('x', LogFileImporter.MaxRecordCharacters / 2) + "\n" +
					new string('y', LogFileImporter.MaxRecordCharacters / 2)
				: new string('x', LogFileImporter.MaxRecordCharacters + 1);
			File.WriteAllText(_path, content);
			Assert.Throws<InvalidDataException>(() => ImportFile(null, 20));
		}

		[TestCase("utf8")]
		[TestCase("utf16le")]
		[TestCase("utf16be")]
		[TestCase("utf32le")]
		[TestCase("utf32be")]
		public void ExplicitBoms_AreReadWithoutLosingUnicode(string kind)
		{
			Encoding encoding;
			switch (kind)
			{
				case "utf8": encoding = new UTF8Encoding(true); break;
				case "utf16le": encoding = new UnicodeEncoding(false, true); break;
				case "utf16be": encoding = new UnicodeEncoding(true, true); break;
				case "utf32le": encoding = new UTF32Encoding(false, true); break;
				default: encoding = new UTF32Encoding(true, true); break;
			}

			const string text = "тест 漢字 🌟";
			File.WriteAllText(_path, text, encoding);
			Assert.That(ImportFile(null, 20).Entries.Single().Message, Is.EqualTo(text));
		}

		[TestCase(0xff)]
		[TestCase(0xc2)]
		public void InvalidUtf8_IsRejected(int invalidByte)
		{
			File.WriteAllBytes(_path, new[] { (byte)'a', (byte)invalidByte });
			Assert.Throws<InvalidDataException>(() => ImportFile(null, 20));
		}

		[Test]
		public void Cancellation_IsObservedBeforeImport()
		{
			File.WriteAllText(_path, "do not import");
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();
			Assert.Catch<OperationCanceledException>(() =>
				LogFileImporter.ImportAsync(_path, null, 20, cancellation.Token).GetAwaiter().GetResult());
		}

		[Test]
		public void ForceRaw_DoesNotTrustKnownLookingHeaders()
		{
			const string line = "[12:00:00.001][INFO][Scope > Work][Network][State] hello";
			File.WriteAllText(_path, line);
			LogFileImportResult result = LogFileImporter.ImportAsync(_path, LogFileImporter.DefaultFormat,
				20, CancellationToken.None, forceRaw: true).GetAwaiter().GetResult();
			Assert.That(result.RawCount, Is.EqualTo(1));
			Assert.That(result.Entries.Single().Message, Is.EqualTo(line));
			Assert.That(result.Entries.Single().Level, Is.EqualTo(LogLevel.None));
		}

		[Test]
		public void SnapshotStream_DoesNotFollowAppends()
		{
			File.WriteAllText(_path, "abc");
			using var source = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using var snapshot = new LogFileSnapshotStream(source);
			File.AppendAllText(_path, "def");
			var buffer = new byte[6];
			Assert.That(snapshot.Read(buffer, 0, buffer.Length), Is.EqualTo(3));
			Assert.That(snapshot.Read(buffer, 3, 3), Is.EqualTo(0));
		}

		private LogFileImportResult Import(string text, string format = LogFileImporter.DefaultFormat, int capacity = 20)
		{
			File.WriteAllText(_path, text, new UTF8Encoding(false));
			return ImportFile(format, capacity);
		}

		private LogFileImportResult ImportFile(string format, int capacity)
		{
			return LogFileImporter.ImportAsync(_path, format, capacity, CancellationToken.None).GetAwaiter().GetResult();
		}
	}
}

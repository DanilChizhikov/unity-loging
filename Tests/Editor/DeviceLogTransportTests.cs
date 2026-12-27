using System;
using System.Collections.Generic;
using System.Text;
using DTech.Logging.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DTech.Logging.Tests
{
	internal sealed class DeviceLogTransportTests
	{
		[Test]
		public void EditorSourcesRegisterAndDisposeIndependently()
		{
			var first = new DeviceLogSource();
			var second = new DeviceLogSource();
			try
			{
				Assert.That(first.Status, Is.EqualTo("Not connected"));
				Assert.That(second.Status, Is.EqualTo("Not connected"));
				Assert.That(first.PlayerId.HasValue, Is.False);
				Assert.That(second.PlayerId.HasValue, Is.False);
				Assert.That(first.Connect(0), Is.False);
				first.Dispose();
				Assert.That(second.Status, Is.EqualTo("Not connected"));
				using var third = new DeviceLogSource();
				Assert.That(third.Status, Is.EqualTo("Not connected"));
			}
			finally
			{
				first.Dispose();
				second.Dispose();
			}

			using var reopened = new DeviceLogSource();
			Assert.That(reopened.Status, Is.EqualTo("Not connected"));
		}

		[Test]
		public void DeviceSettingIsOptInAndDisabledInEditor()
		{
			var settings = ScriptableObject.CreateInstance<LoggerSettings>();
			try
			{
				var serialized = new SerializedObject(settings);
				SerializedProperty property = serialized.FindProperty("_isDeviceLoggingEnabled");
				Assert.That(property.boolValue, Is.False);
				property.boolValue = true;
				serialized.ApplyModifiedPropertiesWithoutUndo();
				Assert.That(settings.IsDeviceLoggingEnabled, Is.False);
			}
			finally
			{
				UnityEngine.Object.DestroyImmediate(settings);
			}
		}

		[Test]
		public void RequestRoundTripsAndRejectsInvalidInput()
		{
			Guid token = Guid.NewGuid();
			var request = new RemoteLogRequest(RemoteLogCommand.Poll, token, 3, 17);
			byte[] bytes = RemoteLogWire.EncodeRequest(request);
			Assert.That(RemoteLogWire.TryDecodeRequest(bytes, out RemoteLogRequest decoded), Is.True);
			Assert.That(decoded.Command, Is.EqualTo(RemoteLogCommand.Poll));
			Assert.That(decoded.Token, Is.EqualTo(token));
			Assert.That(decoded.RequestId, Is.EqualTo(3));
			Assert.That(decoded.After, Is.EqualTo(17));

			Assert.That(RemoteLogWire.TryDecodeRequest(null, out _), Is.False);
			Assert.That(RemoteLogWire.TryDecodeRequest(new byte[bytes.Length + 1], out _), Is.False);
			bytes[0] = 99;
			Assert.That(RemoteLogWire.TryDecodeRequest(bytes, out _), Is.False);
			Assert.That(RemoteLogWire.TryDecodeRequest(RemoteLogWire.EncodeRequest(
				new RemoteLogRequest(RemoteLogCommand.Start, token, 1, 1)), out _), Is.False);
			Assert.That(RemoteLogWire.TryDecodeRequest(RemoteLogWire.EncodeRequest(
				new RemoteLogRequest(RemoteLogCommand.Start, Guid.Empty, 1, 0)), out _), Is.False);
		}

		[Test]
		public void ReplyPreservesStructuredFieldsAndMultilineText()
		{
			var request = new RemoteLogRequest(RemoteLogCommand.Poll, Guid.NewGuid(), 7, 3);
			RemoteLogRecord record = RemoteLogRecord.Capture(LogLevel.Critical, "tag [1]", "Scope > Child",
				"MyState", "<b>literal</b>\nUnicode: 😀", "System.Exception: first\n at Stack()",
				new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local), 21).WithSequence(4);
			byte[] bytes = RemoteLogWire.EncodeReply(RemoteLogReplyStatus.Active, request, 0, 2,
				new List<RemoteLogRecord> { record });

			Assert.That(RemoteLogWire.TryDecodeReply(bytes, out RemoteLogReply reply), Is.True);
			Assert.That(reply.Token, Is.EqualTo(request.Token));
			Assert.That(reply.RequestId, Is.EqualTo(7));
			Assert.That(reply.Dropped, Is.EqualTo(2));
			Assert.That(reply.Records.Length, Is.EqualTo(1));
			RemoteLogRecord decoded = reply.Records[0];
			Assert.That(decoded.Sequence, Is.EqualTo(record.Sequence));
			Assert.That(decoded.Level, Is.EqualTo(record.Level));
			Assert.That(decoded.Tag, Is.EqualTo(record.Tag));
			Assert.That(decoded.Scopes, Is.EqualTo(record.Scopes));
			Assert.That(decoded.StateName, Is.EqualTo(record.StateName));
			Assert.That(decoded.Message, Is.EqualTo(record.Message));
			Assert.That(decoded.Exception, Is.EqualTo(record.Exception));
			Assert.That(decoded.Time.Ticks, Is.EqualTo(record.Time.Ticks));
			Assert.That(decoded.ThreadId, Is.EqualTo(21));
			Assert.That(decoded.Truncated, Is.False);
		}

		[Test]
		public void ReplyBoundsPayloadAndSignalsTruncatedText()
		{
			string large = new string('界', 8000);
			var records = new List<RemoteLogRecord>();
			for (int i = 0; i < RemoteLogWire.MaxRecords; i++)
			{
				records.Add(RemoteLogRecord.Capture(LogLevel.Error, large, large, large, large, large,
					DateTime.Now, 1).WithSequence(i + 1));
			}

			var request = new RemoteLogRequest(RemoteLogCommand.Start, Guid.NewGuid(), 1, 0);
			byte[] bytes = RemoteLogWire.EncodeReply(RemoteLogReplyStatus.Active, request, 0, 0, records);
			Assert.That(bytes.Length, Is.LessThanOrEqualTo(RemoteLogWire.MaxPayloadBytes));
			Assert.That(RemoteLogWire.TryDecodeReply(bytes, out RemoteLogReply reply), Is.True);
			Assert.That(reply.Records.Length, Is.GreaterThan(0).And.LessThan(records.Count));
			foreach (RemoteLogRecord record in reply.Records)
			{
				Assert.That(record.Truncated, Is.True);
				Assert.That(record.Message.Length, Is.LessThanOrEqualTo(RemoteLogRecord.MaxMessageChars));
				Assert.That(record.Message, Does.EndWith("[device log truncated]"));
				Assert.That(record.Exception.Length, Is.LessThanOrEqualTo(RemoteLogRecord.MaxExceptionChars));
			}
		}

		[Test]
		public void ReplyRejectsMalformedOversizedInvalidUtf8AndNonconsecutiveRecords()
		{
			var request = new RemoteLogRequest(RemoteLogCommand.Poll, Guid.NewGuid(), 3, 0);
			byte[] bytes = RemoteLogWire.EncodeReply(RemoteLogReplyStatus.Active, request, 0, 0,
				new List<RemoteLogRecord> { Record(1) });
			Assert.That(RemoteLogWire.TryDecodeReply(new byte[RemoteLogWire.MaxPayloadBytes + 1], out _), Is.False);
			Assert.That(RemoteLogWire.TryDecodeReply(new byte[5], out _), Is.False);
			Assert.That(RemoteLogWire.TryDecodeReply(null, out _), Is.False);
			var padded = new byte[bytes.Length + 1];
			Array.Copy(bytes, padded, bytes.Length);
			Assert.That(RemoteLogWire.TryDecodeReply(padded, out _), Is.False);
			Array.Resize(ref bytes, bytes.Length - 1);
			Assert.That(RemoteLogWire.TryDecodeReply(bytes, out _), Is.False);

			bytes = RemoteLogWire.EncodeReply(RemoteLogReplyStatus.Active, request, 0, 0,
				new List<RemoteLogRecord> { Record(1), Record(3) });
			Assert.That(RemoteLogWire.TryDecodeReply(bytes, out _), Is.False);
			bytes = RemoteLogWire.EncodeReply(RemoteLogReplyStatus.Active, request, 0, 0,
				new List<RemoteLogRecord> { Record(1) });
			byte[] tag = Encoding.UTF8.GetBytes("tag");
			for (int i = 0; i <= bytes.Length - tag.Length; i++)
			{
				if (bytes[i] == tag[0] && bytes[i+1] == tag[1] && bytes[i+2] == tag[2])
				{
					bytes[i] = 0xff;
					break;
				}
			}
			Assert.That(RemoteLogWire.TryDecodeReply(bytes, out _), Is.False);
		}

		[Test]
		public void HistoryRetainsLatestAndReportsExactEviction()
		{
			var history = new RemoteLogHistory(3);
			for (int i = 0; i < 5; i++)
			{
				Assert.That(history.TryAdd(Record(0)), Is.True);
			}
			history.ReportDropped();
			var batch = new List<RemoteLogRecord>();
			Assert.That(history.TryCopyAfter(0, batch, out long missing, out long dropped, out bool valid), Is.True);
			Assert.That(valid, Is.True);
			Assert.That(missing, Is.EqualTo(2));
			Assert.That(dropped, Is.EqualTo(1));
			Assert.That(batch.Count, Is.EqualTo(3));
			Assert.That(batch[0].Sequence, Is.EqualTo(3));
			Assert.That(batch[2].Sequence, Is.EqualTo(5));
			Assert.That(history.TryCopyAfter(4, batch, out missing, out _, out valid), Is.True);
			Assert.That(valid, Is.True);
			Assert.That(missing, Is.Zero);
			Assert.That(batch.Count, Is.EqualTo(1));
			Assert.That(batch[0].Sequence, Is.EqualTo(5));
			Assert.That(history.TryCopyAfter(99, batch, out _, out _, out valid), Is.True);
			Assert.That(valid, Is.False);
		}

		[Test]
		public void SubscriptionRejectsUnsolicitedPollDuplicateAndRetiredStart()
		{
			var subscription = new RemoteLogSubscription();
			Guid first = Guid.NewGuid();
			Guid second = Guid.NewGuid();
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Poll, first, 1, 0),
				0, out RemoteLogReplyStatus status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Expired));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Start, first, 2, 0),
				1, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Active));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Start, second, 1, 0),
				2, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Busy));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Poll, first, 3, 1),
				3, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Active));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Poll, first, 3, 1),
				4, out _), Is.False);
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Stop, first, 4, 1),
				5, out _), Is.False);
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Start, first, 5, 0),
				6, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Expired));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Start, second, 2, 0),
				7, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Active));
			Assert.That(subscription.TryHandle(new RemoteLogRequest(RemoteLogCommand.Poll, second, 3, 0),
				20, out status), Is.True);
			Assert.That(status, Is.EqualTo(RemoteLogReplyStatus.Expired));
		}

		[Test]
		public void EditorSessionRejectsForeignStaleAndDuplicateRepliesAndCountsMissedEntries()
		{
			var buffer = new EditorLogBuffer();
			var session = new DeviceLogSession(buffer, 0);
			var records = new[] { Record(4), Record(5) };
			Assert.That(session.TryBeginRequest(0, out RemoteLogRequest request), Is.True);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active,
				Guid.NewGuid(), request.RequestId, 3, 2, records), 0.1), Is.False);
			var reply = new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token, request.RequestId, 3, 2, records);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active,
				session.Token, request.RequestId + 1, 3, 2, records), 0.1), Is.False);
			Assert.That(session.TryAccept(reply, 0.1), Is.True);
			Assert.That(session.TryAccept(reply, 0.2), Is.False);
			Assert.That(session.Cursor, Is.EqualTo(5));
			Assert.That(session.MissedCount, Is.EqualTo(3));
			Assert.That(session.CaptureDroppedCount, Is.EqualTo(2));
			Assert.That(session.TryBeginRequest(0.3, out request), Is.True);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active,
				session.Token, request.RequestId, 1, 2, new[] { Record(6) }), 0.4), Is.False);

			var entries = new List<LogEntry>();
			buffer.Snapshot(entries);
			Assert.That(entries.Count, Is.EqualTo(2));
			Assert.That(entries[0].Message, Is.EqualTo("message"));
			Assert.That(entries[1].Tag, Is.EqualTo("tag"));
		}

		[Test]
		public void DelayedReplyFromFirstRequestSurvivesRetryAndInvalidatesSiblingReplies()
		{
			var buffer = new EditorLogBuffer();
			var session = new DeviceLogSession(buffer, 0);
			Assert.That(session.TryBeginRequest(0, out RemoteLogRequest start), Is.True);
			Assert.That(session.TryBeginRequest(0.5, out _), Is.False);
			Assert.That(session.TryBeginRequest(0.8, out RemoteLogRequest retry), Is.True);
			Assert.That(retry.Command, Is.EqualTo(start.Command));
			Assert.That(retry.After, Is.EqualTo(start.After));
			Assert.That(retry.Token, Is.EqualTo(start.Token));
			Assert.That(retry.RequestId, Is.GreaterThan(start.RequestId));

			// Initial response RTT exceeds the retry interval.
			var first = new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token, start.RequestId,
				0, 0, new[] { Record(1) });
			Assert.That(session.TryAccept(first, 1.2), Is.True);
			Assert.That(session.HasAcceptedReply, Is.True);
			Assert.That(session.Cursor, Is.EqualTo(1));
			Assert.That(session.TryAccept(first, 1.3), Is.False);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				retry.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 1.3), Is.False);

			Assert.That(session.TryBeginRequest(1.4, out RemoteLogRequest poll), Is.True);
			Assert.That(poll.Command, Is.EqualTo(RemoteLogCommand.Poll));
			Assert.That(poll.After, Is.EqualTo(1));
			Assert.That(session.TryBeginRequest(2.2, out RemoteLogRequest pollRetry), Is.True);
			Assert.That(pollRetry.After, Is.EqualTo(1));
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				poll.RequestId, 0, 0, new[] { Record(2) }), 2.5), Is.True);
			Assert.That(session.IsPendingReply(new RemoteLogReply(RemoteLogReplyStatus.Busy, session.Token,
				pollRetry.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 2.6), Is.False);

			var entries = new List<LogEntry>();
			buffer.Snapshot(entries);
			Assert.That(entries.Count, Is.EqualTo(2));
			Assert.That(session.Cursor, Is.EqualTo(2));
		}

		[Test]
		public void FailedRetriesDoNotInvalidateAnEarlierRequestOrExtendTimeout()
		{
			var buffer = new EditorLogBuffer();
			var session = new DeviceLogSession(buffer, 0);
			Assert.That(session.TryBeginRequest(0, out RemoteLogRequest initial), Is.True);
			Assert.That(session.TryBeginRequest(0.8, out RemoteLogRequest failed), Is.True);
			session.RemoveFailedRequest(failed.RequestId);
			Assert.That(session.IsPendingReply(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				failed.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 1.0), Is.False);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				initial.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 1.1), Is.True);
			Assert.That(session.TryBeginRequest(1.3, out RemoteLogRequest poll), Is.True);

			for (int i = 1; i <= 6; i++)
			{
				Assert.That(session.TryBeginRequest(1.3 + 0.76 * i, out _), Is.True);
			}

			Assert.That(session.IsTimedOut(6.09), Is.False);
			Assert.That(session.IsTimedOut(6.11), Is.True);
			Assert.That(session.TryBeginRequest(6.11, out _), Is.False);
			Assert.That(session.TryAccept(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				poll.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 6.11), Is.False);
			RemoteLogRequest stop = session.Stop();
			Assert.That(stop.Command, Is.EqualTo(RemoteLogCommand.Stop));
			Assert.That(stop.RequestId, Is.GreaterThan(poll.RequestId));
			Assert.That(session.TryBeginRequest(6.0, out _), Is.False);
			Assert.That(session.IsPendingReply(new RemoteLogReply(RemoteLogReplyStatus.Active, session.Token,
				poll.RequestId, 0, 0, Array.Empty<RemoteLogRecord>()), 6.0), Is.False);
		}

		private static RemoteLogRecord Record(long sequence) => RemoteLogRecord.Capture(LogLevel.Warning,
			"tag", "scope", "state", "message", "exception", DateTime.Now, 1).WithSequence(sequence);
	}
}

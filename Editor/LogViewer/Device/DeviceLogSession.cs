using System;

namespace DTech.Logging.Editor
{
	internal sealed class DeviceLogSession
	{
		public const double ReplyTimeout = 5.0;
		public const double RetryInterval = 0.75;
		private const double PollInterval = 0.15;
		private const int MaxPendingRequests = 8;

		private readonly EditorLogBuffer _buffer;
		private readonly long[] _pendingRequests = new long[MaxPendingRequests];
		private int _pendingCount;
		private bool _stopped;
		private long _nextRequestId;
		private double _lastReplyAt;
		private double _nextRequestAt;

		public Guid Token { get; } = Guid.NewGuid();
		public long Cursor { get; private set; }
		public long MissedCount { get; private set; }
		public long CaptureDroppedCount { get; private set; }
		public long TruncatedCount { get; private set; }
		public bool HasAcceptedReply { get; private set; }
		public bool HasPendingRequests => _pendingCount > 0;

		public DeviceLogSession(EditorLogBuffer buffer, double now)
		{
			_buffer = buffer;
			_lastReplyAt = now;
			_nextRequestAt = now;
		}

		public bool IsTimedOut(double now) => now - _lastReplyAt >= ReplyTimeout;

		public bool TryBeginRequest(double now, out RemoteLogRequest request)
		{
			request = default;
			if (_stopped || IsTimedOut(now) || now < _nextRequestAt || _pendingCount >= MaxPendingRequests)
			{
				return false;
			}

			// All outstanding retries request the same cursor. Keep their exact IDs until the
			// first valid answer arrives; replacing the ID would starve higher-latency links.
			long requestId = ++_nextRequestId;
			_pendingRequests[_pendingCount++] = requestId;
			_nextRequestAt = now + RetryInterval;
			request = new RemoteLogRequest(HasAcceptedReply ? RemoteLogCommand.Poll : RemoteLogCommand.Start,
				Token, requestId, Cursor);
			return true;
		}

		public void RemoveFailedRequest(long requestId)
		{
			int index = Array.IndexOf(_pendingRequests, requestId, 0, _pendingCount);
			if (index >= 0)
			{
				_pendingRequests[index] = _pendingRequests[--_pendingCount];
			}
		}

		public RemoteLogRequest Stop()
		{
			_stopped = true;
			_pendingCount = 0;
			return new RemoteLogRequest(RemoteLogCommand.Stop, Token, ++_nextRequestId, Cursor);
		}

		public bool IsPendingReply(in RemoteLogReply reply, double now) =>
			!IsTimedOut(now) && reply.Token == Token && reply.RequestId > 0 &&
			Array.IndexOf(_pendingRequests, reply.RequestId, 0, _pendingCount) >= 0;

		public bool TryAccept(in RemoteLogReply reply, double now)
		{
			if (!IsPendingReply(reply, now) || reply.Status != RemoteLogReplyStatus.Active ||
			    reply.Dropped < CaptureDroppedCount || reply.Records == null)
			{
				return false;
			}

			RemoteLogRecord[] records = reply.Records;
			if (records.Length > 0)
			{
				if (records[0].Sequence <= Cursor || records[0].Sequence - Cursor - 1 != reply.Missing)
				{
					return false;
				}

				for (int i = 1; i < records.Length; i++)
				{
					if (records[i - 1].Sequence == long.MaxValue || records[i].Sequence != records[i - 1].Sequence + 1)
					{
						return false;
					}
				}
			}
			else if (reply.Missing != 0)
			{
				return false;
			}

			MissedCount += reply.Missing;
			CaptureDroppedCount = reply.Dropped;
			foreach (RemoteLogRecord record in records)
			{
				_buffer.Add(new LogEntry(record.Level, record.Tag, record.Scopes, record.StateName,
					record.Message, record.Exception, record.Time, -1, record.ThreadId));
				Cursor = record.Sequence;
				if (record.Truncated)
				{
					TruncatedCount++;
				}
			}

			// Discard the other replies belonging to this cursor, including delayed empty batches.
			_pendingCount = 0;
			HasAcceptedReply = true;
			_lastReplyAt = now;
			_nextRequestAt = now + PollInterval;
			return true;
		}
	}
}

using System;

namespace DTech.Logging.Editor
{
	internal sealed class DeviceLogSession
	{
		private readonly EditorLogBuffer _buffer;
		public Guid Token { get; } = Guid.NewGuid();
		public long Cursor { get; private set; }
		public long MissedCount { get; private set; }
		public long CaptureDroppedCount { get; private set; }
		public long TruncatedCount { get; private set; }

		public DeviceLogSession(EditorLogBuffer buffer)
		{
			_buffer = buffer;
		}

		public bool TryAccept(in RemoteLogReply reply, long pendingRequestId)
		{
			if (pendingRequestId <= 0 || reply.Token != Token || reply.RequestId != pendingRequestId ||
			    reply.Status != RemoteLogReplyStatus.Active || reply.Dropped < CaptureDroppedCount ||
			    reply.Records == null)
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

			return true;
		}
	}
}

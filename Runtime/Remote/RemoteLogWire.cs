#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DTech.Logging
{
	internal enum RemoteLogCommand : byte
	{
		Start = 1,
		Poll = 2,
		Stop = 3,
	}

	internal enum RemoteLogReplyStatus : byte
	{
		Active = 1,
		Busy = 2,
		Expired = 3,
		InvalidCursor = 4,
	}

	internal readonly struct RemoteLogRequest
	{
		public readonly RemoteLogCommand Command;
		public readonly Guid Token;
		public readonly long RequestId;
		public readonly long After;

		public RemoteLogRequest(RemoteLogCommand command, Guid token, long requestId, long after)
		{
			Command = command;
			Token = token;
			RequestId = requestId;
			After = after;
		}
	}

	internal readonly struct RemoteLogReply
	{
		public readonly RemoteLogReplyStatus Status;
		public readonly Guid Token;
		public readonly long RequestId;
		public readonly long Missing;
		public readonly long Dropped;
		public readonly RemoteLogRecord[] Records;

		public RemoteLogReply(RemoteLogReplyStatus status, Guid token, long requestId, long missing,
			long dropped, RemoteLogRecord[] records)
		{
			Status = status;
			Token = token;
			RequestId = requestId;
			Missing = missing;
			Dropped = dropped;
			Records = records;
		}
	}

	internal static class RemoteLogWire
	{
		public static readonly Guid RequestMessageId = new("190182dbbb4a42048d14576c067c78ff");
		public static readonly Guid ReplyMessageId = new("8c11ba8159fc4ca097f3dd9062f92df0");

		public const int MaxRecords = 32;
		public const int MaxPayloadBytes = 64 * 1024;
		private const byte Version = 1;
		private const int RequestBytes = 34;
		private const int ReplyHeaderBytes = 44;
		private const int RecordFixedBytes = 32;
		private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
		private static readonly Encoding WriteUtf8 = new UTF8Encoding(false, false);

		public static byte[] EncodeRequest(in RemoteLogRequest request)
		{
			using var stream = new MemoryStream(RequestBytes);
			using var writer = new BinaryWriter(stream);
			writer.Write(Version);
			writer.Write((byte)request.Command);
			writer.Write(request.Token.ToByteArray());
			writer.Write(request.RequestId);
			writer.Write(request.After);
			return stream.ToArray();
		}

		public static bool TryDecodeRequest(byte[] bytes, out RemoteLogRequest request)
		{
			request = default;
			if (bytes == null || bytes.Length != RequestBytes || bytes[0] != Version)
			{
				return false;
			}

			using var reader = new BinaryReader(new MemoryStream(bytes, false));
			reader.ReadByte();
			var command = (RemoteLogCommand)reader.ReadByte();
			var token = new Guid(reader.ReadBytes(16));
			long requestId = reader.ReadInt64();
			long after = reader.ReadInt64();
			if (command < RemoteLogCommand.Start || command > RemoteLogCommand.Stop ||
			    token == Guid.Empty || requestId <= 0 || after < 0 ||
			    (command == RemoteLogCommand.Start && after != 0))
			{
				return false;
			}

			request = new RemoteLogRequest(command, token, requestId, after);
			return true;
		}

		public static byte[] EncodeReply(RemoteLogReplyStatus status, in RemoteLogRequest request,
			long missing, long dropped, List<RemoteLogRecord> records)
		{
			using var stream = new MemoryStream(1024);
			using var writer = new BinaryWriter(stream);
			writer.Write(Version);
			writer.Write((byte)status);
			writer.Write(request.Token.ToByteArray());
			writer.Write(request.RequestId);
			writer.Write(missing);
			writer.Write(dropped);
			long countPosition = stream.Position;
			writer.Write((ushort)0);
			ushort count = 0;
			if (status == RemoteLogReplyStatus.Active)
			{
				foreach (RemoteLogRecord record in records)
				{
					if (count >= MaxRecords || stream.Length + ByteSize(record) > MaxPayloadBytes)
					{
						break;
					}

					WriteRecord(writer, record);
					count++;
				}
			}

			stream.Position = countPosition;
			writer.Write(count);
			return stream.ToArray();
		}

		public static bool TryDecodeReply(byte[] bytes, out RemoteLogReply reply)
		{
			reply = default;
			if (bytes == null || bytes.Length < ReplyHeaderBytes || bytes.Length > MaxPayloadBytes ||
			    bytes[0] != Version)
			{
				return false;
			}

			try
			{
				using var stream = new MemoryStream(bytes, false);
				using var reader = new BinaryReader(stream);
				reader.ReadByte();
				var status = (RemoteLogReplyStatus)reader.ReadByte();
				var token = new Guid(reader.ReadBytes(16));
				long requestId = reader.ReadInt64();
				long missing = reader.ReadInt64();
				long dropped = reader.ReadInt64();
				int count = reader.ReadUInt16();
				if (status < RemoteLogReplyStatus.Active || status > RemoteLogReplyStatus.InvalidCursor ||
				    token == Guid.Empty || requestId <= 0 || missing < 0 || dropped < 0 ||
				    count > MaxRecords || count > (stream.Length - stream.Position) / RecordFixedBytes ||
				    (status != RemoteLogReplyStatus.Active && (count != 0 || missing != 0 || dropped != 0)) ||
				    (missing > 0 && count == 0))
				{
					return false;
				}

				var records = new RemoteLogRecord[count];
				long previous = 0;
				for (int i = 0; i < count; i++)
				{
					long sequence = reader.ReadInt64();
					var level = (LogLevel)reader.ReadByte();
					byte truncated = reader.ReadByte();
					long ticks = reader.ReadInt64();
					int thread = reader.ReadInt32();
					if (sequence <= 0 || (previous > 0 && (previous == long.MaxValue || sequence != previous + 1)) ||
					    level < LogLevel.Trace || level > LogLevel.Critical || truncated > 1 ||
					    ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks || thread <= 0)
					{
						return false;
					}

					records[i] = new RemoteLogRecord(sequence, level,
						ReadString(reader, RemoteLogRecord.MaxTagChars),
						ReadString(reader, RemoteLogRecord.MaxScopeChars),
						ReadString(reader, RemoteLogRecord.MaxStateChars),
						ReadString(reader, RemoteLogRecord.MaxMessageChars),
						ReadString(reader, RemoteLogRecord.MaxExceptionChars),
						new DateTime(ticks, DateTimeKind.Unspecified), thread, truncated != 0);
					previous = sequence;
				}

				if (stream.Position != stream.Length)
				{
					return false;
				}

				reply = new RemoteLogReply(status, token, requestId, missing, dropped, records);
				return true;
			}
			catch (Exception exception) when (exception is IOException || exception is InvalidDataException || exception is ArgumentException)
			{
				return false;
			}
		}

		private static int ByteSize(in RemoteLogRecord record) =>
			RecordFixedBytes + WriteUtf8.GetByteCount(record.Tag) + WriteUtf8.GetByteCount(record.Scopes) +
			WriteUtf8.GetByteCount(record.StateName) + WriteUtf8.GetByteCount(record.Message) +
			WriteUtf8.GetByteCount(record.Exception);

		private static void WriteRecord(BinaryWriter writer, in RemoteLogRecord record)
		{
			writer.Write(record.Sequence);
			writer.Write((byte)record.Level);
			writer.Write((byte)(record.Truncated ? 1 : 0));
			writer.Write(record.Time.Ticks);
			writer.Write(record.ThreadId);
			WriteString(writer, record.Tag);
			WriteString(writer, record.Scopes);
			WriteString(writer, record.StateName);
			WriteString(writer, record.Message);
			WriteString(writer, record.Exception);
		}

		private static void WriteString(BinaryWriter writer, string value)
		{
			byte[] bytes = WriteUtf8.GetBytes(value);
			writer.Write((ushort)bytes.Length);
			writer.Write(bytes);
		}

		private static string ReadString(BinaryReader reader, int maxChars)
		{
			int length = reader.ReadUInt16();
			if (length > maxChars * 3 || length > reader.BaseStream.Length - reader.BaseStream.Position)
			{
				throw new InvalidDataException("Invalid device log text length.");
			}

			string value = StrictUtf8.GetString(reader.ReadBytes(length));
			if (value.Length > maxChars)
			{
				throw new InvalidDataException("Invalid device log character count.");
			}

			return value;
		}
	}
}
#endif

using System;
using System.IO;

namespace DTech.Logging.Editor
{
	// Read-only view of the byte length observed when opening the file. The caller owns the file stream.
	internal sealed class LogFileSnapshotStream : Stream
	{
		private readonly FileStream _file;
		private readonly long _length;

		public LogFileSnapshotStream(FileStream file)
		{
			_file = file;
			_length = file.Length;
		}

		public override bool CanRead => true;
		public override bool CanSeek => true;
		public override bool CanWrite => false;
		public override long Length => _length;
		public override long Position
		{
			get => _file.Position;
			set => _file.Position = value;
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			int allowed = (int)Math.Max(0, Math.Min(count, _length - Position));
			if (allowed == 0)
			{
				return 0;
			}

			int read = _file.Read(buffer, offset, allowed);
			if (read == 0)
			{
				throw new IOException("The log file was shortened during import.");
			}

			return read;
		}

		public override long Seek(long offset, SeekOrigin origin) => origin == SeekOrigin.End
			? _file.Seek(_length + offset, SeekOrigin.Begin) : _file.Seek(offset, origin);

		public override void Flush() => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}

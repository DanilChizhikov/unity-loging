using System.IO;
using System.Text;

namespace DTech.Logging.Editor
{
	// Explicitly flush the decoder at EOF so a truncated multibyte sequence cannot disappear silently.
	internal sealed class StrictLogFileTextReader : TextReader
	{
		private readonly Stream _stream;
		private readonly Decoder _decoder;
		private readonly byte[] _bytes = new byte[8192];
		private int _position;
		private int _count;
		private bool _eof;

		public StrictLogFileTextReader(Stream stream, Encoding encoding)
		{
			_stream = stream;
			_decoder = encoding.GetDecoder();
		}

		public override int Read(char[] buffer, int index, int count)
		{
			if (count == 0)
			{
				return 0;
			}

			while (true)
			{
				if (!_eof && _position == _count)
				{
					_count = _stream.Read(_bytes, 0, _bytes.Length);
					_position = 0;
					_eof = _count == 0;
				}

				_decoder.Convert(_bytes, _position, _count - _position, buffer, index, count, _eof,
					out int bytesUsed, out int charsUsed, out bool completed);
				_position += bytesUsed;

				if (charsUsed > 0 || (_eof && completed))
				{
					return charsUsed;
				}
			}
		}
	}
}

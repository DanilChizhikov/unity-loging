using System.IO;
using System.Text;
using System.Threading;

namespace DTech.Logging.Editor
{
	internal sealed class BoundedLogFileLineReader
	{
		private readonly TextReader _reader;
		private readonly int _maxCharacters;
		private readonly char[] _buffer = new char[8192];
		private readonly StringBuilder _line = new StringBuilder();
		private int _position;
		private int _count;

		public BoundedLogFileLineReader(TextReader reader, int maxCharacters)
		{
			_reader = reader;
			_maxCharacters = maxCharacters;
		}

		public bool ReadLine(CancellationToken cancellationToken, out string line, out string ending)
		{
			_line.Clear();
			ending = string.Empty;
			int character;
			while ((character = ReadCharacter(cancellationToken)) >= 0)
			{
				if (character == '\n')
				{
					ending = "\n";
					break;
				}

				if (character == '\r')
				{
					ending = "\r";
					if (ReadCharacter(cancellationToken) == '\n')
					{
						ending = "\r\n";
					}
					else if (_count > 0 && _position > 0)
					{
						_position--;
					}
					break;
				}

				if (_line.Length >= _maxCharacters)
				{
					throw new InvalidDataException("A log line exceeds the supported 1 Mi-character limit.");
				}

				_line.Append((char)character);
			}

			line = _line.ToString();
			return character >= 0 || line.Length > 0;
		}

		private int ReadCharacter(CancellationToken cancellationToken)
		{
			if (_position == _count)
			{
				cancellationToken.ThrowIfCancellationRequested();
				_count = _reader.Read(_buffer, 0, _buffer.Length);
				_position = 0;
				if (_count == 0)
				{
					return -1;
				}
			}

			return _buffer[_position++];
		}
	}
}

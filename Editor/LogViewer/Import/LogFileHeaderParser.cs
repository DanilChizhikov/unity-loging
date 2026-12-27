using System;
using System.Collections.Generic;
using System.Globalization;

namespace DTech.Logging.Editor
{
	internal sealed class LogFileHeaderParser
	{
		private const string DatePrefix = "DATE_TIME:";
		private const string ScopePrefix = "Scope > ";

		private enum Field
		{
			Date,
			Level,
			Scope,
			Tag,
			State
		}

		internal readonly struct Header
		{
			public readonly LogLevel Level;
			public readonly DateTime Time;
			public readonly string Tag;
			public readonly string Scope;
			public readonly string State;
			public readonly string Message;
			public readonly bool IsPartial;

			public Header(LogLevel level, DateTime time, string tag, string scope, string state,
				string message, bool isPartial)
			{
				Level = level;
				Time = time;
				Tag = tag;
				Scope = scope;
				State = state;
				Message = message;
				IsPartial = isPartial;
			}
		}

		private readonly Field[] _fields;
		private readonly int _requiredCount;
		private readonly string _dateFormat;
		private readonly bool _timeOnly;

		private LogFileHeaderParser(Field[] fields, int requiredCount, string dateFormat, bool timeOnly)
		{
			_fields = fields;
			_requiredCount = requiredCount;
			_dateFormat = dateFormat;
			_timeOnly = timeOnly;
		}

		// Only invert bracketed built-in templates with mandatory fields first.
		// Literal text, custom replacers and arbitrary date formats cannot be reversed reliably.
		public static LogFileHeaderParser Create(string format)
		{
			if (string.IsNullOrEmpty(format) || format.Length > 256)
			{
				return null;
			}

			var fields = new List<Field>(5);
			string dateFormat = null;
			int requiredCount = 0;
			bool timeOnly = false;
			bool optionalSeen = false;
			int position = 0;
			while (position < format.Length)
			{
				if (!TryReadBracket(format, ref position, out string token))
				{
					return null;
				}

				Field field;
				switch (token)
				{
					case "LOG_LEVEL": field = Field.Level; break;
					case "LOG_SCOPE": field = Field.Scope; break;
					case "LOG_TAG": field = Field.Tag; break;
					case "LOG_STATE": field = Field.State; break;
					default:
						if (!token.StartsWith(DatePrefix, StringComparison.Ordinal))
						{
							return null;
						}

						field = Field.Date;
						dateFormat = token.Substring(DatePrefix.Length);
						if (!IsSupportedDateFormat(dateFormat, out timeOnly))
						{
							return null;
						}
						break;
				}

				if (fields.Contains(field))
				{
					return null;
				}

				if (field < Field.Scope)
				{
					if (optionalSeen)
					{
						return null;
					}
					requiredCount++;
				}
				else
				{
					optionalSeen = true;
				}

				fields.Add(field);
			}

			return fields.Contains(Field.Level)
				? new LogFileHeaderParser(fields.ToArray(), requiredCount, dateFormat, timeOnly)
				: null;
		}

		public bool TryParse(string line, out Header header)
		{
			header = default;
			int position = 0;
			DateTime time = default;
			LogLevel level = LogLevel.None;
			for (int i = 0; i < _requiredCount; i++)
			{
				if (!TryReadBracket(line, ref position, out string value))
				{
					return false;
				}

				if (_fields[i] == Field.Date)
				{
					if (!TryParseTime(value, out time))
					{
						return false;
					}
				}
				else if (!TryParseLevel(value, out level))
				{
					return false;
				}
			}

			int optionalCount = _fields.Length - _requiredCount;
			var values = new string[optionalCount];
			int valueCount = 0;
			while (position < line.Length && line[position] == '[')
			{
				if (valueCount >= optionalCount || !TryReadBracket(line, ref position, out string value))
				{
					header = new Header(level, time, null, null, null, line, true);
					return true;
				}

				values[valueCount++] = value;
			}

			// The writer always inserts a single separator space before the body.
			if (position >= line.Length || line[position] != ' ')
			{
				header = new Header(level, time, null, null, null, line, true);
				return true;
			}

			// Missing optional segments have no placeholders in the legacy format.
			// Only assign metadata when exactly one feasible mapping exists.
			string tag = null;
			string scope = null;
			string state = null;
			int matches = 0;
			for (int mask = 0; mask < 1 << optionalCount; mask++)
			{
				int valueIndex = 0;
				string possibleTag = null;
				string possibleScope = null;
				string possibleState = null;
				bool valid = true;
				for (int i = 0; i < optionalCount; i++)
				{
					if ((mask & (1 << i)) == 0)
					{
						continue;
					}

					if (valueIndex >= valueCount || string.IsNullOrEmpty(values[valueIndex]))
					{
						valid = false;
						break;
					}

					string value = values[valueIndex++];
					switch (_fields[_requiredCount + i])
					{
						case Field.Scope:
							valid = value.StartsWith(ScopePrefix, StringComparison.Ordinal);
							possibleScope = value;
							break;
						case Field.Tag:
							possibleTag = value;
							break;
						case Field.State:
							possibleState = value;
							break;
					}

					if (!valid)
					{
						break;
					}
				}

				if (!valid || valueIndex != valueCount)
				{
					continue;
				}

				matches++;
				tag = possibleTag;
				scope = possibleScope;
				state = possibleState;
			}

			header = matches == 1
				? new Header(level, time, tag, scope, state, line.Substring(position + 1), false)
				: new Header(level, time, null, null, null, line, true);
			return true;
		}

		private bool TryParseTime(string value, out DateTime time)
		{
			const DateTimeStyles styles = DateTimeStyles.NoCurrentDateDefault;
			if (!DateTime.TryParseExact(value, _dateFormat, CultureInfo.InvariantCulture, styles, out time) &&
				!DateTime.TryParseExact(value, _dateFormat, CultureInfo.CurrentCulture, styles, out time))
			{
				return false;
			}

			if (_timeOnly)
			{
				time = LogFileImporter.TimeOnlyDate.Add(time.TimeOfDay);
			}

			return true;
		}

		private static bool IsSupportedDateFormat(string format, out bool timeOnly)
		{
			timeOnly = format == "HH:mm:ss.fff" || format == "HH:mm:ss";
			return timeOnly || format == "yyyy-MM-dd HH:mm:ss.fff" || format == "yyyy-MM-dd HH:mm:ss" ||
				format == "yyyy-MM-ddTHH:mm:ss.fff" || format == "yyyy-MM-ddTHH:mm:ss" ||
				format == "yyyy/MM/dd HH:mm:ss.fff" || format == "yyyy/MM/dd HH:mm:ss";
		}

		private static bool TryReadBracket(string text, ref int position, out string value)
		{
			value = null;
			if (position >= text.Length || text[position] != '[')
			{
				return false;
			}

			int start = position + 1;
			int end = text.IndexOf(']', start);
			if (end < 0 || text.IndexOf('[', start, end - start) >= 0)
			{
				return false;
			}

			value = text.Substring(start, end - start);
			position = end + 1;
			return true;
		}

		private static bool TryParseLevel(string value, out LogLevel level)
		{
			switch (value)
			{
				case "TRACE": level = LogLevel.Trace; return true;
				case "DEBUG": level = LogLevel.Debug; return true;
				case "INFO": level = LogLevel.Information; return true;
				case "WARN": level = LogLevel.Warning; return true;
				case "ERROR": level = LogLevel.Error; return true;
				case "CRIT": level = LogLevel.Critical; return true;
				default: level = LogLevel.None; return false;
			}
		}
	}
}

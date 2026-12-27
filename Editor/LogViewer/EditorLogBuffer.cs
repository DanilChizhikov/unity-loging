using System;
using System.Collections.Generic;
using System.Threading;

namespace DTech.Logging.Editor
{
	internal sealed class EditorLogBuffer
	{
		public const int DefaultCapacity = 10000;
		public const int MinCapacity = 16;
		public const int MaxCapacity = 100000;

		private readonly object _gate = new object();

		private LogEntry[] _ring;
		private int _head;
		private int _count;
		private int _version;
		private long _nextSequence;

		public static EditorLogBuffer Shared { get; } = new EditorLogBuffer();

		public int Version => Volatile.Read(ref _version);

		public int Capacity
		{
			get
			{
				lock (_gate)
				{
					return _ring.Length;
				}
			}
		}

		public EditorLogBuffer(int capacity = DefaultCapacity)
		{
			_ring = new LogEntry[ClampCapacity(capacity)];
		}

		public void Add(in LogEntry entry)
		{
			lock (_gate)
			{
				LogEntry sequencedEntry = entry.WithSequence(++_nextSequence);
				int capacity = _ring.Length;
				if (_count < capacity)
				{
					int tail = (_head + _count) % capacity;
					_ring[tail] = sequencedEntry;
					_count++;
				}
				else
				{
					_ring[_head] = sequencedEntry;
					_head = (_head + 1) % capacity;
				}

				Bump();
			}
		}

		public void Clear()
		{
			lock (_gate)
			{
				Array.Clear(_ring, 0, _ring.Length);
				_head = 0;
				_count = 0;
				Bump();
			}
		}

		public void Snapshot(List<LogEntry> dest)
		{
			if (dest == null)
			{
				throw new ArgumentNullException(nameof(dest));
			}

			lock (_gate)
			{
				dest.Clear();
				if (dest.Capacity < _count)
				{
					dest.Capacity = _count;
				}

				int capacity = _ring.Length;
				for (int i = 0; i < _count; i++)
				{
					dest.Add(_ring[(_head + i) % capacity]);
				}
			}
		}

		public void SetCapacity(int capacity)
		{
			capacity = ClampCapacity(capacity);

			lock (_gate)
			{
				if (capacity == _ring.Length)
				{
					return;
				}

				int keep = Math.Min(_count, capacity);
				var resized = new LogEntry[capacity];
				int oldCapacity = _ring.Length;
				int skip = _count - keep;
				for (int i = 0; i < keep; i++)
				{
					resized[i] = _ring[(_head + skip + i) % oldCapacity];
				}

				_ring = resized;
				_head = 0;
				_count = keep;
				Bump();
			}
		}

		internal static int ClampCapacity(int capacity)
		{
			return Math.Min(Math.Max(capacity, MinCapacity), MaxCapacity);
		}

		private void Bump()
		{
			Volatile.Write(ref _version, _version + 1);
		}
	}
}

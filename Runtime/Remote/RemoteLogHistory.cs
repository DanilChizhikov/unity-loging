#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Threading;

namespace DTech.Logging
{
	internal sealed class RemoteLogHistory
	{
		public const int DefaultCapacity = 256;
		private readonly object _gate = new();
		private readonly RemoteLogRecord[] _ring;
		private int _head;
		private int _count;
		private long _sequence;
		private long _dropped;

		public RemoteLogHistory(int capacity = DefaultCapacity)
		{
			if (capacity < 1 || capacity > DefaultCapacity)
			{
				throw new ArgumentOutOfRangeException(nameof(capacity));
			}

			_ring = new RemoteLogRecord[capacity];
		}

		// A diagnostic stream must never wait for a contended lock on the producer.
		public bool TryAdd(in RemoteLogRecord record)
		{
			if (!Monitor.TryEnter(_gate))
			{
				Interlocked.Increment(ref _dropped);
				return false;
			}

			try
			{
				int tail = (_head + _count) % _ring.Length;
				_ring[tail] = record.WithSequence(++_sequence);
				if (_count == _ring.Length)
				{
					_head = (_head + 1) % _ring.Length;
				}
				else
				{
					_count++;
				}

				return true;
			}
			finally
			{
				Monitor.Exit(_gate);
			}
		}

		public void ReportDropped() => Interlocked.Increment(ref _dropped);

		public bool TryCopyAfter(long after, List<RemoteLogRecord> destination, out long missing,
			out long dropped, out bool validCursor)
		{
			destination.Clear();
			missing = 0;
			dropped = Interlocked.Read(ref _dropped);
			validCursor = false;
			if (!Monitor.TryEnter(_gate))
			{
				return false;
			}

			try
			{
				validCursor = after >= 0 && after <= _sequence;
				if (!validCursor || _count == 0)
				{
					return true;
				}

				long oldest = _ring[_head].Sequence;
				missing = Math.Max(0, oldest - 1 - after);
				int skip = (int)Math.Max(0, after + 1 - oldest);
				for (int i = skip; i < _count && destination.Count < RemoteLogWire.MaxRecords; i++)
				{
					destination.Add(_ring[(_head + i) % _ring.Length]);
				}

				return true;
			}
			finally
			{
				Monitor.Exit(_gate);
			}
		}
	}
}
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;

namespace DTech.Logging
{
	// Per player, at most one editor subscriber. Unity PlayerConnection sends to its connected editor,
	// not to an independently addressable editor. This lease is not an authentication mechanism.
	internal sealed class RemoteLogSubscription
	{
		private const double LeaseSeconds = 10;
		private const int RetiredCapacity = 16;
		private readonly Guid[] _retired = new Guid[RetiredCapacity];
		private int _nextRetired;
		private Guid _token;
		private long _lastRequest;
		private double _expires;

		public bool TryHandle(in RemoteLogRequest request, double now, out RemoteLogReplyStatus status)
		{
			status = RemoteLogReplyStatus.Expired;
			if (_token != Guid.Empty && now >= _expires)
			{
				Retire();
			}

			if (request.Command == RemoteLogCommand.Stop)
			{
				if (request.Token == _token && request.RequestId > _lastRequest)
				{
					Retire();
				}

				return false;
			}

			if (request.Command == RemoteLogCommand.Start)
			{
				if (_token == Guid.Empty)
				{
					if (Array.IndexOf(_retired, request.Token) >= 0)
					{
						return true;
					}

					_token = request.Token;
					_lastRequest = 0;
				}
				else if (_token != request.Token)
				{
					status = RemoteLogReplyStatus.Busy;
					return true;
				}
			}

			if (_token != request.Token)
			{
				return true;
			}

			if (request.RequestId <= _lastRequest)
			{
				return false;
			}

			_lastRequest = request.RequestId;
			_expires = now + LeaseSeconds;
			status = RemoteLogReplyStatus.Active;
			return true;
		}

		public void Retire()
		{
			if (_token == Guid.Empty)
			{
				return;
			}

			_retired[_nextRetired] = _token;
			_nextRetired = (_nextRetired + 1) % _retired.Length;
			_token = Guid.Empty;
			_lastRequest = 0;
		}
	}
}
#endif

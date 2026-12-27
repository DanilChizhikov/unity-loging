using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Networking.PlayerConnection;
using UnityEngine.Networking.PlayerConnection;

namespace DTech.Logging.Editor
{
	internal sealed class DeviceLogSource : IDisposable
	{
		private const double PollInterval = 0.15;
		private const double RetryInterval = 0.75;
		private const double Timeout = 5.0;

		private readonly EditorConnection _connection;
		private bool _disposed;
		private bool _registered;

		private DeviceLogSession _session;
		private long _nextRequestId;
		private long _pendingRequestId;
		private bool _started;
		private double _lastReplyAt;
		private double _nextPollAt;
		private double _pendingSentAt;

		public event Action Changed;
		public EditorLogBuffer Buffer { get; }
		public int? PlayerId { get; private set; }
		public string PlayerName { get; private set; }
		public string Status { get; private set; } = "Not connected";
		public long MissedCount => _session?.MissedCount ?? 0;
		public long CaptureDroppedCount => _session?.CaptureDroppedCount ?? 0;
		public long TruncatedCount => _session?.TruncatedCount ?? 0;

		public IReadOnlyList<ConnectedPlayer> ConnectedPlayers
		{
			get
			{
				var players = new List<ConnectedPlayer>();
				if (_disposed || _connection == null)
				{
					return players;
				}

				List<ConnectedPlayer> connected = _connection.ConnectedPlayers;
				if (connected != null)
				{
					foreach (ConnectedPlayer player in connected)
					{
						// EditorConnection interprets player ID zero as a broadcast.
						if (player != null && player.playerId != 0)
						{
							players.Add(player);
						}
					}
				}

				return players;
			}
		}

		public DeviceLogSource(int capacity = EditorLogBuffer.DefaultCapacity)
		{
			Buffer = new EditorLogBuffer(capacity);
			_connection = EditorConnection.instance;
			_registered = DeviceLogConnectionHub.Subscribe(MessageHandler, PlayerConnectedHandler,
				PlayerDisconnectedHandler);
			if (!_registered)
			{
				_disposed = true;
				Status = "Connection unavailable";
				return;
			}

			EditorApplication.update += OnUpdate;
			AssemblyReloadEvents.beforeAssemblyReload += Dispose;
			EditorApplication.quitting += Dispose;
		}

		public bool Connect(int playerId)
		{
			if (_disposed || playerId == 0)
			{
				return false;
			}

			ConnectedPlayer selected = FindPlayer(playerId);
			if (selected == null)
			{
				return false;
			}

			Stop("Disconnected", false);
			Buffer.Clear();
			_session = new DeviceLogSession(Buffer);
			PlayerId = playerId;
			PlayerName = string.IsNullOrEmpty(selected.name) ? $"Player {playerId}" : $"{selected.name} ({playerId})";
			_nextRequestId = 0;
			_pendingRequestId = 0;
			_started = false;
			_lastReplyAt = EditorApplication.timeSinceStartup;
			_nextPollAt = _lastReplyAt;
			Status = "Waiting for device";
			Changed?.Invoke();
			return true;
		}

		public void Disconnect() => Stop("Disconnected", true);

		public void Dispose()
		{
			if (_disposed)
			{
				return;
			}

			Stop("Disconnected", false);
			_disposed = true;
			EditorApplication.update -= OnUpdate;
			AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
			EditorApplication.quitting -= Dispose;
			if (_registered)
			{
				DeviceLogConnectionHub.Unsubscribe(MessageHandler, PlayerConnectedHandler, PlayerDisconnectedHandler);
				_registered = false;
			}

			Changed = null;
		}

		private void OnUpdate()
		{
			if (_disposed || !PlayerId.HasValue)
			{
				return;
			}

			int playerId = PlayerId.Value;
			if (FindPlayer(playerId) == null)
			{
				Stop("Connection lost", true);
				return;
			}

			double now = EditorApplication.timeSinceStartup;
			if (now - _lastReplyAt >= Timeout)
			{
				Stop(_started ? "Connection lost" :
					"No response (enable Device Logging in player settings and rebuild)", true);
				return;
			}

			if (_pendingRequestId != 0 && now - _pendingSentAt < RetryInterval || now < _nextPollAt)
			{
				return;
			}

			long requestId = ++_nextRequestId;
			var request = new RemoteLogRequest(_started ? RemoteLogCommand.Poll : RemoteLogCommand.Start,
				_session.Token, requestId, _session.Cursor);
			_pendingRequestId = requestId;
			_pendingSentAt = now;
			_nextPollAt = now + PollInterval;
			if (!TrySend(playerId, request))
			{
				_pendingRequestId = 0;
				_nextPollAt = now + RetryInterval;
			}
		}

		private void MessageHandler(MessageEventArgs args)
		{
			if (_disposed || PlayerId != args.playerId || _pendingRequestId == 0 ||
			    !RemoteLogWire.TryDecodeReply(args.data, out RemoteLogReply reply) ||
			    reply.Token != _session.Token || reply.RequestId != _pendingRequestId)
			{
				return;
			}

			if (reply.Status != RemoteLogReplyStatus.Active)
			{
				Stop(reply.Status switch
				{
					RemoteLogReplyStatus.Busy => "Device stream busy",
					RemoteLogReplyStatus.Expired => "Device stream expired",
					_ => "Device cursor invalid",
				}, true);
				return;
			}

			long priorDropped = CaptureDroppedCount;
			long priorMissed = MissedCount;
			long priorTruncated = TruncatedCount;
			if (!_session.TryAccept(reply, _pendingRequestId))
			{
				return;
			}

			_pendingRequestId = 0;
			_lastReplyAt = EditorApplication.timeSinceStartup;
			bool statusChanged = !_started;
			_started = true;
			Status = "Streaming";
			if (statusChanged || priorDropped != CaptureDroppedCount || priorMissed != MissedCount ||
			    priorTruncated != TruncatedCount)
			{
				Changed?.Invoke();
			}
		}

		private void Stop(string status, bool notify)
		{
			int? playerId = PlayerId;
			PlayerId = null;
			_pendingRequestId = 0;
			_started = false;
			Status = status;
			if (playerId.HasValue && _session != null && FindPlayer(playerId.Value) != null)
			{
				var request = new RemoteLogRequest(RemoteLogCommand.Stop, _session.Token,
					++_nextRequestId, _session.Cursor);
				TrySend(playerId.Value, request);
			}

			if (notify)
			{
				Changed?.Invoke();
			}
		}

		private bool TrySend(int playerId, in RemoteLogRequest request)
		{
			if (playerId == 0)
			{
				return false;
			}

			try
			{
				return _connection.TrySend(RemoteLogWire.RequestMessageId,
					RemoteLogWire.EncodeRequest(request), playerId);
			}
			catch (Exception)
			{
				// Disconnect and socket backpressure are handled by the bounded polling timeout.
				return false;
			}
		}

		private ConnectedPlayer FindPlayer(int id)
		{
			List<ConnectedPlayer> players = _connection?.ConnectedPlayers;
			if (players != null)
			{
				foreach (ConnectedPlayer player in players)
				{
					if (player != null && player.playerId == id && id != 0)
					{
						return player;
					}
				}
			}

			return null;
		}

		private void PlayerConnectedHandler(int playerId) => Changed?.Invoke();

		private void PlayerDisconnectedHandler(int playerId)
		{
			if (PlayerId == playerId)
			{
				Stop("Connection lost", false);
			}

			Changed?.Invoke();
		}
	}
}

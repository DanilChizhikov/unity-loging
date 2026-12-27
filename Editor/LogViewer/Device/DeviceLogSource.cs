using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Networking.PlayerConnection;
using UnityEngine.Networking.PlayerConnection;

namespace DTech.Logging.Editor
{
	internal sealed class DeviceLogSource : IDisposable
	{
		private readonly EditorConnection _connection;
		private bool _disposed;
		private bool _registered;

		private DeviceLogSession _session;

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
			_session = new DeviceLogSession(Buffer, EditorApplication.timeSinceStartup);
			PlayerId = playerId;
			PlayerName = string.IsNullOrEmpty(selected.name) ? $"Player {playerId}" : $"{selected.name} ({playerId})";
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
			if (_session.IsTimedOut(now))
			{
				Stop(_session.HasAcceptedReply ? "Connection lost" :
					"No response (enable Device Logging in player settings and rebuild)", true);
				return;
			}

			if (_session.TryBeginRequest(now, out RemoteLogRequest request) && !TrySend(playerId, request))
			{
				_session.RemoveFailedRequest(request.RequestId);
			}
		}

		private void MessageHandler(MessageEventArgs args)
		{
			double now = EditorApplication.timeSinceStartup;
			if (_disposed || PlayerId != args.playerId || !_session.HasPendingRequests ||
			    !RemoteLogWire.TryDecodeReply(args.data, out RemoteLogReply reply) ||
			    !_session.IsPendingReply(reply, now))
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
			bool statusChanged = !_session.HasAcceptedReply;
			if (!_session.TryAccept(reply, now))
			{
				return;
			}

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
			Status = status;
			if (playerId.HasValue && _session != null)
			{
				RemoteLogRequest request = _session.Stop();
				if (FindPlayer(playerId.Value) != null)
				{
					TrySend(playerId.Value, request);
				}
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

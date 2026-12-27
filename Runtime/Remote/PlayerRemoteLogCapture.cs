#if DEVELOPMENT_BUILD && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking.PlayerConnection;
using UnityEngine.Scripting;

namespace DTech.Logging
{
	[Preserve]
	internal static class PlayerRemoteLogCapture
	{
		private static volatile RemoteLogHistory _history;
		private static RemoteLogSubscription _subscription;
		private static List<RemoteLogRecord> _batch;
		private static PlayerConnection _connection;
		private static int _mainThread;
		private static bool _requestRegistered;
		private static bool _disconnectRegistered;

		public static bool IsEnabled => _history != null;

		public static void Initialize(LoggerSettings settings)
		{
			if (settings == null || !settings.IsDeviceLoggingEnabled || IsEnabled)
			{
				return;
			}

			_mainThread = Thread.CurrentThread.ManagedThreadId;
			_batch = new List<RemoteLogRecord>(RemoteLogWire.MaxRecords);
			_subscription = new RemoteLogSubscription();
			try
			{
				_connection = PlayerConnection.instance;
				_connection.Register(RemoteLogWire.RequestMessageId, RequestHandler);
				_requestRegistered = true;
				_connection.RegisterDisconnection(DisconnectedHandler);
				_disconnectRegistered = true;
				Application.quitting += Shutdown;
				_history = new RemoteLogHistory();
			}
			catch (Exception exception)
			{
				Shutdown();
				Debug.LogWarning("[DTech.Logging] Device logging could not start: " + exception.GetType().Name);
			}
		}

		public static void Capture(in RemoteLogRecord record) => _history?.TryAdd(record);

		public static void ReportDropped() => _history?.ReportDropped();

		private static void RequestHandler(MessageEventArgs args)
		{
			RemoteLogHistory history = _history;
			if (history == null || Thread.CurrentThread.ManagedThreadId != _mainThread ||
			    !_connection.isConnected || !RemoteLogWire.TryDecodeRequest(args.data, out RemoteLogRequest request) ||
			    !_subscription.TryHandle(request, Time.realtimeSinceStartupAsDouble, out RemoteLogReplyStatus status))
			{
				return;
			}

			long missing = 0;
			long dropped = 0;
			_batch.Clear();
			if (status == RemoteLogReplyStatus.Active)
			{
				// Retry on the next editor poll rather than wait for the producer.
				if (!history.TryCopyAfter(request.After, _batch, out missing, out dropped, out bool validCursor))
				{
					return;
				}

				if (!validCursor)
				{
					status = RemoteLogReplyStatus.InvalidCursor;
					missing = 0;
					dropped = 0;
					_subscription.Retire();
				}
			}

			try
			{
				byte[] reply = RemoteLogWire.EncodeReply(status, request, missing, dropped, _batch);
				// TrySend returns immediately if the socket ring buffer is full.
				_connection.TrySend(RemoteLogWire.ReplyMessageId, reply);
			}
			catch (Exception)
			{
				// A disconnected or congested profiler transport is not an application failure.
				_subscription.Retire();
			}
		}

		private static void DisconnectedHandler(int playerId) => _subscription?.Retire();

		private static void Shutdown()
		{
			_history = null;
			Application.quitting -= Shutdown;
			if (_connection != null)
			{
				if (_requestRegistered)
				{
					_connection.Unregister(RemoteLogWire.RequestMessageId, RequestHandler);
				}

				if (_disconnectRegistered)
				{
					_connection.UnregisterDisconnection(DisconnectedHandler);
				}
			}

			_requestRegistered = false;
			_disconnectRegistered = false;
			_connection = null;
			_subscription = null;
			_batch = null;
		}
	}
}
#endif

using System;
using UnityEditor.Networking.PlayerConnection;
using UnityEngine;
using UnityEngine.Networking.PlayerConnection;

namespace DTech.Logging.Editor
{
	// EditorConnection registers persistent UnityEvent listeners. Instance methods on ordinary
	// managed objects cannot be registered, so own a single set of static listeners and fan out.
	internal static class DeviceLogConnectionHub
	{
		private static event Action<MessageEventArgs> MessageReceived;
		private static event Action<int> PlayerConnected;
		private static event Action<int> PlayerDisconnected;
		private static int _subscriberCount;
		private static bool _messageRegistered;
		private static bool _connectionRegistered;
		private static bool _disconnectionRegistered;

		public static bool Subscribe(Action<MessageEventArgs> message, Action<int> connected, Action<int> disconnected)
		{
			if (_subscriberCount == 0)
			{
				EditorConnection connection = EditorConnection.instance;
				try
				{
					connection.Initialize();
					connection.Register(RemoteLogWire.ReplyMessageId, MessageHandler);
					_messageRegistered = true;
					connection.RegisterConnection(ConnectedHandler);
					_connectionRegistered = true;
					connection.RegisterDisconnection(DisconnectedHandler);
					_disconnectionRegistered = true;
				}
				catch (Exception exception)
				{
					Unregister(connection);
					Debug.LogWarning("[DTech.Logging] Device connection registration failed: " +
						exception.GetType().Name);
					return false;
				}
			}

			MessageReceived += message;
			PlayerConnected += connected;
			PlayerDisconnected += disconnected;
			_subscriberCount++;
			return true;
		}

		public static void Unsubscribe(Action<MessageEventArgs> message, Action<int> connected, Action<int> disconnected)
		{
			if (_subscriberCount == 0)
			{
				return;
			}

			MessageReceived -= message;
			PlayerConnected -= connected;
			PlayerDisconnected -= disconnected;
			_subscriberCount--;
			if (_subscriberCount == 0)
			{
				Unregister(EditorConnection.instance);
			}
		}

		private static void Unregister(EditorConnection connection)
		{
			if (_messageRegistered)
			{
				TryUnregister(() => connection.Unregister(RemoteLogWire.ReplyMessageId, MessageHandler));
				_messageRegistered = false;
			}

			if (_connectionRegistered)
			{
				TryUnregister(() => connection.UnregisterConnection(ConnectedHandler));
				_connectionRegistered = false;
			}

			if (_disconnectionRegistered)
			{
				TryUnregister(() => connection.UnregisterDisconnection(DisconnectedHandler));
				_disconnectionRegistered = false;
			}
		}

		private static void TryUnregister(Action unregister)
		{
			try
			{
				unregister();
			}
			catch (Exception exception)
			{
				Debug.LogWarning("[DTech.Logging] Device connection cleanup failed: " + exception.GetType().Name);
			}
		}

		private static void MessageHandler(MessageEventArgs args) => MessageReceived?.Invoke(args);
		private static void ConnectedHandler(int playerId) => PlayerConnected?.Invoke(playerId);
		private static void DisconnectedHandler(int playerId) => PlayerDisconnected?.Invoke(playerId);
	}
}

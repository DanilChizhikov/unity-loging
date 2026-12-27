using System;
using UnityEditor;
using UnityEngine;

namespace DTech.Logging.Editor
{
	[InitializeOnLoad]
	internal static class LogViewerSettingsProvider
	{
		private const string Folder = "Assets/Logging/Editor";
		private const string AssetPath = Folder + "/LogViewerSettings.asset";
		private const string SettingsMenuPath = "Project/DTech/Log Viewer";

		private static LogViewerSettings _cached;

		internal static event Action SettingsChanged;

		static LogViewerSettingsProvider()
		{
			// Read existing settings after editor import without creating an asset on startup.
			EditorApplication.delayCall += NotifySettingsChanged;
			EditorApplication.playModeStateChanged += OnPlayModeChanged;
			Undo.undoRedoPerformed += NotifySettingsChanged;
		}

		public static LogViewerSettings GetOrCreate()
		{
			LogViewerSettings existing = LoadExisting();
			if (existing != null)
			{
				return existing;
			}

			if (!AssetDatabase.IsValidFolder("Assets/Logging"))
			{
				AssetDatabase.CreateFolder("Assets", "Logging");
			}

			if (!AssetDatabase.IsValidFolder(Folder))
			{
				AssetDatabase.CreateFolder("Assets/Logging", "Editor");
			}

			_cached = ScriptableObject.CreateInstance<LogViewerSettings>();
			AssetDatabase.CreateAsset(_cached, AssetPath);
			AssetDatabase.SaveAssets();
			NotifySettingsChanged();
			return _cached;
		}

		internal static void NotifySettingsChanged()
		{
			LogViewerSettings settings = LoadExisting();
			ApplySettings(EditorLogBuffer.Shared, settings);
			SettingsChanged?.Invoke();
		}

		private static LogViewerSettings LoadExisting()
		{
			if (_cached == null)
			{
				_cached = AssetDatabase.LoadAssetAtPath<LogViewerSettings>(AssetPath);
			}

			return _cached;
		}

		private static void OnPlayModeChanged(PlayModeStateChange change)
		{
			if (change != PlayModeStateChange.ExitingEditMode)
			{
				return;
			}

			PrepareForPlay(EditorLogBuffer.Shared, LoadExisting());
		}

		internal static void ApplySettings(EditorLogBuffer buffer, LogViewerSettings settings)
		{
			buffer.SetCapacity(settings != null ? settings.MaxBufferSize : EditorLogBuffer.DefaultCapacity);
		}

		internal static void PrepareForPlay(EditorLogBuffer buffer, LogViewerSettings settings)
		{
			ApplySettings(buffer, settings);
			if (settings == null || settings.ClearOnPlay)
			{
				buffer.Clear();
			}
		}

		public static void Ping()
		{
			LogViewerSettings settings = GetOrCreate();
			Selection.activeObject = settings;
			EditorGUIUtility.PingObject(settings);
		}

		[SettingsProvider]
		private static SettingsProvider CreateProvider()
		{
			LogViewerSettings settings = GetOrCreate();
			var provider = AssetSettingsProvider.CreateProviderFromObject(SettingsMenuPath, settings);
			provider.keywords = new[] { "log", "logger", "viewer", "logcat", "tag", "color", "highlight", "dtech" };
			return provider;
		}
	}
}

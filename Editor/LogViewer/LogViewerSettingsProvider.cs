using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DTech.Logging.Editor
{
	[InitializeOnLoad]
	internal static class LogViewerSettingsProvider
	{
		private const string AssetPath = "Assets/Logging/Editor/LogViewerSettings.asset";
		private const string SettingsMenuPath = "Project/DTech/Log Viewer";

		private static LogViewerSettings _cached;

		internal static event Action SettingsChanged;

		static LogViewerSettingsProvider()
		{
			// Read existing settings after editor import without creating an asset on startup.
			EditorApplication.delayCall += NotifySettingsChanged;
			EditorApplication.playModeStateChanged += OnPlayModeChanged;
			Undo.undoRedoPerformed += NotifySettingsChanged;
			AssemblyReloadEvents.beforeAssemblyReload += ReleaseTemporarySettings;
		}

		public static LogViewerSettings GetOrCreate()
		{
			LogViewerSettings existing = LoadExisting();
			if (existing != null)
			{
				return existing;
			}

			_cached = LoadOrCreateAtPath(AssetPath, out string warning);
			if (!string.IsNullOrEmpty(warning))
			{
				Debug.LogWarning(warning);
			}

			NotifySettingsChanged();
			return _cached;
		}

		internal static LogViewerSettings LoadOrCreateAtPath(string assetPath, out string warning)
		{
			warning = null;
			LogViewerSettings settings = null;
			try
			{
				if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
				{
					warning = TemporarySettingsWarning(assetPath, "Settings can only be created under Assets.");
					return CreateTemporarySettings();
				}

				LogViewerSettings existing = LoadMainSettings(assetPath);
				if (existing != null)
				{
					return existing;
				}

				string folder = Path.GetDirectoryName(assetPath).Replace('\\', '/');
				if (!EnsureAssetFolder(folder) || IsOccupied(assetPath))
				{
					warning = TemporarySettingsWarning(assetPath, "The path is already occupied or unavailable.");
				}
				else
				{
					settings = ScriptableObject.CreateInstance<LogViewerSettings>();
					AssetDatabase.CreateAsset(settings, assetPath);
					if (EditorUtility.IsPersistent(settings))
					{
						AssetDatabase.SaveAssetIfDirty(settings);
						return settings;
					}

					warning = TemporarySettingsWarning(assetPath, "The asset could not be created.");
				}
			}
			catch (Exception exception)
			{
				if (settings != null && EditorUtility.IsPersistent(settings))
				{
					warning = $"Log Viewer settings were created at '{assetPath}', but could not be saved: {exception.Message}";
					return settings;
				}

				warning = TemporarySettingsWarning(assetPath, exception.Message);
			}

			// AssetDatabase.CreateAsset replaces an existing asset at the destination. A
			// wrong-type, unimported or damaged file must never be used as that destination.
			if (settings == null)
			{
				return CreateTemporarySettings();
			}

			settings.hideFlags = HideFlags.HideAndDontSave;
			return settings;
		}

		private static LogViewerSettings CreateTemporarySettings()
		{
			var settings = ScriptableObject.CreateInstance<LogViewerSettings>();
			settings.hideFlags = HideFlags.HideAndDontSave;
			return settings;
		}

		private static LogViewerSettings LoadMainSettings(string assetPath)
		{
			// A compatible sub-asset in an unrelated main asset is not the settings asset.
			return AssetDatabase.LoadMainAssetAtPath(assetPath) as LogViewerSettings;
		}

		private static bool EnsureAssetFolder(string folder)
		{
			if (string.IsNullOrEmpty(folder))
			{
				return false;
			}

			if (AssetDatabase.IsValidFolder(folder))
			{
				return true;
			}

			if (!folder.StartsWith("Assets/", StringComparison.Ordinal) || IsOccupied(folder))
			{
				return false;
			}

			string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
			if (string.IsNullOrEmpty(parent) || !EnsureAssetFolder(parent))
			{
				return false;
			}

			return !string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(folder)))
				&& AssetDatabase.IsValidFolder(folder);
		}

		private static bool IsOccupied(string assetPath)
		{
			if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(assetPath)))
			{
				return true;
			}

			// Check the filesystem as well: a broken or not-yet-imported asset may have no GUID.
			string path = Path.Combine(Application.dataPath, assetPath.Substring("Assets/".Length));
			return FileSystemEntryExists(path) || FileSystemEntryExists(path + ".meta");
		}

		private static bool FileSystemEntryExists(string path)
		{
			if (File.Exists(path) || Directory.Exists(path))
			{
				return true;
			}

			// File.Exists returns false for a dangling link on some platforms.
			string directory = Path.GetDirectoryName(path);
			if (!Directory.Exists(directory))
			{
				return false;
			}

			foreach (string entry in Directory.EnumerateFileSystemEntries(directory, Path.GetFileName(path)))
			{
				return true;
			}

			return false;
		}

		private static string TemporarySettingsWarning(string path, string reason)
		{
			return $"Log Viewer settings at '{path}' could not be used. {reason} " +
				"Existing files were preserved. Temporary settings will not be saved.";
		}

		private static void ReleaseTemporarySettings()
		{
			if (_cached != null && !EditorUtility.IsPersistent(_cached))
			{
				UnityEngine.Object.DestroyImmediate(_cached);
				_cached = null;
			}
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
				// Loading only, without creating an asset, is deliberate during editor startup.
				// If loading fails, GetOrCreate will report the reason and use transient settings.
				try
				{
					_cached = LoadMainSettings(AssetPath);
				}
				catch (Exception)
				{
					_cached = null;
				}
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

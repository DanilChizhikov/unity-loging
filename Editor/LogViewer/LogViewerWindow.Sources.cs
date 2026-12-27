using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Networking.PlayerConnection;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DTech.Logging.Editor
{
	internal sealed partial class LogViewerWindow
	{
		internal enum SourceKind
		{
			Editor,
			File,
			Device,
		}

		private static readonly LogLevel[] _allLevels =
		{
			LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning,
			LogLevel.Error, LogLevel.Critical, LogLevel.None,
		};

		private sealed class SourceViewState
		{
			public readonly HashSet<LogLevel> Levels;
			public string Search = string.Empty;
			public string Tag;
			public long Sequence;

			public SourceViewState(IEnumerable<LogLevel> levels)
			{
				Levels = new HashSet<LogLevel>(levels);
			}
		}

		private sealed class FileLoad
		{
			public readonly string Path;
			public readonly CancellationTokenSource Cancellation;
			public readonly Task<LogFileImportResult> Task;

			public FileLoad(string path, CancellationTokenSource cancellation, Task<LogFileImportResult> task)
			{
				Path = path;
				Cancellation = cancellation;
				Task = task;
			}
		}

		private readonly SourceViewState[] _sourceViews =
		{
			new SourceViewState(_displayLevels),
			new SourceViewState(_allLevels),
			new SourceViewState(_displayLevels),
		};

		private SourceKind _source;
		private EditorLogBuffer _editorBuffer = EditorLogBuffer.Shared;
		private EditorLogBuffer _fileBuffer = new EditorLogBuffer(EditorLogBuffer.MinCapacity);
		private DeviceLogSource _deviceSource;
		private int _deviceChanged;
		private int? _selectedPlayerId;

		private FileLoad _fileLoad;
		private LogFileImportResult _fileResult;
		private string _filePath;
		private string _fileError;
		private string _fileAttemptPath;
		private long? _selectionOverride;

		private ToolbarButton _sourceMenu;
		private Label _editorCaption;
		private VisualElement _fileActions;
		private Label _fileCaption;
		private VisualElement _deviceActions;
		private ToolbarButton _playerMenu;
		private ToolbarButton _connectButton;
		private VisualElement _sourceStatus;
		private Label _sourceStatusText;

		private bool IsFileSource => _source == SourceKind.File;
		private LogLevel[] AvailableLevels => IsFileSource ? _allLevels : _displayLevels;

		private void BuildSourceBar()
		{
			_sourceMenu = rootVisualElement.Q<ToolbarButton>("source-menu");
			_editorCaption = rootVisualElement.Q<Label>("source-caption");
			_fileActions = rootVisualElement.Q<VisualElement>("file-actions");
			_fileCaption = rootVisualElement.Q<Label>("file-caption");
			_deviceActions = rootVisualElement.Q<VisualElement>("device-actions");
			_playerMenu = rootVisualElement.Q<ToolbarButton>("player-menu");
			_connectButton = rootVisualElement.Q<ToolbarButton>("btn-connect");
			_sourceStatus = rootVisualElement.Q<VisualElement>("source-status");
			_sourceStatusText = rootVisualElement.Q<Label>("source-status-text");

			_sourceMenu.clicked += ShowSourceMenu;
			rootVisualElement.Q<ToolbarButton>("open-file").clicked += OpenLogFile;
			_playerMenu.clicked += ShowPlayerMenu;
			_connectButton.clicked += ToggleDeviceConnection;

			_sourceMenu.tooltip = "Select an independent log source";
			_fileCaption.enableRichText = false;
			_playerMenu.enableRichText = false;
			_sourceStatusText.enableRichText = false;
		}

		private static string SourceName(SourceKind source)
		{
			switch (source)
			{
				case SourceKind.File: return "Log file";
				case SourceKind.Device: return "Device live";
				default: return "Editor live";
			}
		}

		private void ShowSourceMenu()
		{
			var menu = new GenericMenu();
			foreach (SourceKind source in Enum.GetValues(typeof(SourceKind)))
			{
				SourceKind captured = source;
				menu.AddItem(new GUIContent(SourceName(source)), source == _source, () => SwitchSource(captured));
			}

			menu.DropDown(_sourceMenu.worldBound);
		}

		internal void SwitchSource(SourceKind source)
		{
			if (_source == source || _list == null)
			{
				return;
			}

			SaveSourceView();
			if (_levelPopupOpen)
			{
				CloseLevelMenu(false);
			}

			_source = source;
			_buffer = BufferForSource();
			SourceViewState state = _sourceViews[(int)source];
			_enabledLevels.Clear();
			_enabledLevels.UnionWith(state.Levels);
			_search = state.Search;
			_tagFilter = state.Tag;
			_selectionOverride = state.Sequence;

			rootVisualElement.Q<ToolbarSearchField>("search-field").SetValueWithoutNotify(_search);
			_rawLevelOption.style.display = IsFileSource ? DisplayStyle.Flex : DisplayStyle.None;
			UpdateTagMenu();
			RefreshSourceControls();
			RefreshSourceSnapshot();
		}

		private void SaveSourceView()
		{
			SourceViewState state = _sourceViews[(int)_source];
			state.Levels.Clear();
			state.Levels.UnionWith(_enabledLevels);
			state.Search = _search;
			state.Tag = _tagFilter;
			int index = _list.selectedIndex;
			state.Sequence = index >= 0 && index < _filtered.Count ? _filtered[index].Sequence : 0;
		}

		private EditorLogBuffer BufferForSource()
		{
			switch (_source)
			{
				case SourceKind.File:
					return _fileBuffer;
				case SourceKind.Device:
					EnsureDeviceSource();
					return _deviceSource.Buffer;
				default:
					return _editorBuffer;
			}
		}

		private void RefreshSourceSnapshot()
		{
			_lastVersion = _buffer.Version;
			_buffer.Snapshot(_snapshot);
			RebuildFiltered(false);
		}

		internal void ClearActiveSource()
		{
			if (IsFileSource)
			{
				AbandonFileLoad();
				_fileResult = null;
				_fileError = null;
				_fileAttemptPath = null;
				RefreshSourceControls();
			}

			_buffer.Clear();
			_selectionOverride = 0;
			RefreshSourceSnapshot();
		}

		private void OpenLogFile()
		{
			if (!IsFileSource)
			{
				return;
			}

			string path = EditorUtility.OpenFilePanel("Open a log file", string.Empty, string.Empty);
			if (string.IsNullOrEmpty(path))
			{
				return;
			}

			// Read the asset on the editor thread. The importer receives only plain values.
			LoggerSettings settings = Resources.Load<LoggerSettings>(nameof(LoggerSettings));
			string format = settings != null ? settings.FileFormatString : LogFileImporter.DefaultFormat;
			bool forceRaw = settings != null && settings.PlacementReplacers.Count > 0;
			StartFileLoad(path, format, forceRaw);
		}

		internal void StartFileLoad(string path, string configuredFormat, bool forceRaw = false)
		{
			AbandonFileLoad();
			var cancellation = new CancellationTokenSource();
			_fileError = null;
			_fileAttemptPath = path;
			try
			{
				Task<LogFileImportResult> task = LogFileImporter.ImportAsync(path, configuredFormat,
					_settings.MaxBufferSize, cancellation.Token, forceRaw);
				_fileLoad = new FileLoad(path, cancellation, task);
			}
			catch (Exception exception)
			{
				cancellation.Dispose();
				_fileError = exception.Message;
			}

			if (IsFileSource)
			{
				RefreshSourceControls();
				RebuildFiltered(false);
			}
		}

		private void AbandonFileLoad()
		{
			FileLoad load = _fileLoad;
			_fileLoad = null;
			if (load == null)
			{
				return;
			}

			load.Cancellation.Cancel();
			// The file reader may still be using its token. The detached continuation observes
			// any fault and disposes the CTS after the worker exits, without touching the window.
			load.Task.ContinueWith(task =>
			{
				_ = task.Exception;
				load.Cancellation.Dispose();
			}, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
		}

		private void PollSources()
		{
			CompleteFileLoad();
			if (Interlocked.Exchange(ref _deviceChanged, 0) != 0)
			{
				if (_source == SourceKind.Device)
				{
					RefreshSourceControls();
					UpdateSourceFooter();
					UpdateEmptyHint();
				}
			}
		}

		private void CompleteFileLoad()
		{
			FileLoad load = _fileLoad;
			if (load == null || !load.Task.IsCompleted)
			{
				return;
			}

			_fileLoad = null;
			load.Cancellation.Dispose();
			if (load.Task.Status == TaskStatus.RanToCompletion)
			{
				ApplyImportedFile(load.Path, load.Task.Result);
			}
			else
			{
				_fileError = load.Task.Exception?.GetBaseException().Message ?? "Import canceled.";
			}

			if (IsFileSource)
			{
				RefreshSourceControls();
				RebuildFiltered(false);
			}
		}

		internal void ApplyImportedFile(string path, LogFileImportResult result)
		{
			// A new ring prevents sequence identity from leaking across imports. Its capacity is
			// fixed to the imported entries, independent of later changes to the live buffer limit.
			var buffer = new EditorLogBuffer(result.Entries.Count);
			foreach (LogEntry entry in result.Entries)
			{
				buffer.Add(entry);
			}

			_fileBuffer = buffer;
			_fileResult = result;
			_filePath = path;
			_fileError = null;
			_fileAttemptPath = null;

			SourceViewState state = _sourceViews[(int)SourceKind.File];
			state.Sequence = 0;
			state.Tag = null;

			if (IsFileSource)
			{
				_buffer = _fileBuffer;
				_tagFilter = null;
				_selectionOverride = 0;
				UpdateTagMenu();
				RefreshSourceControls();
				RefreshSourceSnapshot();
			}
		}

		private void EnsureDeviceSource()
		{
			if (_deviceSource != null)
			{
				return;
			}

			_deviceSource = new DeviceLogSource(_settings.MaxBufferSize);
			_deviceSource.Changed += DeviceSourceChangedHandler;
			Interlocked.Exchange(ref _deviceChanged, 1);
		}

		private void DeviceSourceChangedHandler()
		{
			Interlocked.Exchange(ref _deviceChanged, 1);
		}

		private void ShowPlayerMenu()
		{
			if (_source != SourceKind.Device || _deviceSource.PlayerId.HasValue)
			{
				return;
			}

			var menu = new GenericMenu();
			IReadOnlyList<ConnectedPlayer> players = _deviceSource.ConnectedPlayers;
			if (players.Count == 0)
			{
				menu.AddDisabledItem(new GUIContent("No connected players"));
			}

			foreach (ConnectedPlayer player in players)
			{
				int playerId = player.playerId;
				// GenericMenu treats slashes as submenu separators, so display player names literally.
				string label = PlayerLabel(player).Replace("/", "／");
				menu.AddItem(new GUIContent(label), _selectedPlayerId == playerId, () =>
				{
					_selectedPlayerId = playerId;
					RefreshSourceControls();
				});
			}

			menu.AddSeparator(string.Empty);
			menu.AddItem(new GUIContent("Open Unity Profiler…"), false,
				() => EditorApplication.ExecuteMenuItem("Window/Analysis/Profiler"));
			menu.DropDown(_playerMenu.worldBound);
		}

		private static string PlayerLabel(ConnectedPlayer player)
		{
			return string.IsNullOrEmpty(player.name) ? $"Player {player.playerId}" : $"{player.name} ({player.playerId})";
		}

		private void ToggleDeviceConnection()
		{
			if (_source != SourceKind.Device)
			{
				return;
			}

			if (_deviceSource.PlayerId.HasValue)
			{
				_deviceSource.Disconnect();
			}
			else if (_selectedPlayerId.HasValue && _deviceSource.Connect(_selectedPlayerId.Value))
			{
				// Connect starts a fresh device session. Do not keep selection or a stale tag.
				_tagFilter = null;
				_selectionOverride = 0;
				UpdateTagMenu();
				RefreshSourceSnapshot();
			}

			RefreshSourceControls();
			UpdateSourceFooter();
			UpdateEmptyHint();
		}

		private void ReleaseSources()
		{
			AbandonFileLoad();
			if (_deviceSource != null)
			{
				_deviceSource.Changed -= DeviceSourceChangedHandler;
				_deviceSource.Dispose();
				_deviceSource = null;
			}
		}

		private void RefreshSourceControls()
		{
			if (_sourceMenu == null)
			{
				return;
			}

			_sourceMenu.text = SourceName(_source) + " ▾";
			_viewRoot.EnableInClassList("lvw-device-source", _source == SourceKind.Device);
			UpdateEditorCaptionVisibility(_viewRoot.ClassListContains("lvw-compact"));
			_fileActions.style.display = IsFileSource ? DisplayStyle.Flex : DisplayStyle.None;
			_deviceActions.style.display = _source == SourceKind.Device ? DisplayStyle.Flex : DisplayStyle.None;
			_sourceStatus.EnableInClassList("lvw-file-mode", IsFileSource);
			_sourceStatus.EnableInClassList("lvw-offline", false);
			_sourceStatus.EnableInClassList("lvw-source-error", false);
			_sourceStatus.EnableInClassList("lvw-source-warning", false);
			_copyButton.tooltip = IsFileSource ? "Copy original file record" : "Copy the selected log and its metadata";
			switch (_source)
			{
				case SourceKind.File:
					RefreshFileControls();
					break;
				case SourceKind.Device:
					RefreshDeviceControls();
					break;
				default:
					SetSourceStatus("Capturing", "Capturing DTech.Logging messages from the Editor.");
					break;
			}
		}

		private void UpdateEditorCaptionVisibility(bool compact)
		{
			if (_editorCaption != null)
			{
				_editorCaption.style.display = _source == SourceKind.Editor && !compact
					? DisplayStyle.Flex : DisplayStyle.None;
			}
		}

		private void RefreshFileControls()
		{
			// The caption always identifies the file currently shown, not a pending replacement.
			_fileCaption.text = string.IsNullOrEmpty(_filePath) ? "No file selected"
				: FileDisplayLabel(_filePath, _fileAttemptPath);
			_fileCaption.tooltip = _filePath ?? "Open a log file to inspect.";
			if (_fileLoad != null)
			{
				string status = $"Loading {_fileLoad.Path}. The previous view remains until import completes.";
				_fileCaption.tooltip += "\n" + status;
				SetSourceStatus($"Loading {FileDisplayLabel(_fileLoad.Path, _filePath)}…", status);
			}
			else if (!string.IsNullOrEmpty(_fileError))
			{
				_sourceStatus.EnableInClassList("lvw-source-error", true);
				string status = $"Import failed ({_fileAttemptPath}): {_fileError}";
				_fileCaption.tooltip += "\n" + status;
				SetSourceStatus($"Import failed: {FileDisplayLabel(_fileAttemptPath, _filePath)}", status);
			}
			else if (_fileResult != null)
			{
				string status = _fileResult.OmittedCount > 0 ? $"Loaded ({_fileResult.OmittedCount:N0} omitted)" : "File loaded";
				SetSourceStatus(status, FileSummary());
			}
			else
			{
				SetSourceStatus(string.IsNullOrEmpty(_filePath) ? "No file" : "View cleared",
					"The original file is unchanged.");
			}
		}

		internal static string FileDisplayLabel(string path, string otherPath)
		{
			if (string.IsNullOrEmpty(path))
			{
				return "Unknown file";
			}

			string label = Path.GetFileName(path);
			if (string.IsNullOrEmpty(otherPath) || string.Equals(path, otherPath, StringComparison.Ordinal) ||
				!string.Equals(label, Path.GetFileName(otherPath), StringComparison.OrdinalIgnoreCase))
			{
				return label;
			}

			// If the basenames match, show enough trailing directories to distinguish the two
			// files. Full absolute paths remain in the tooltips, even for a docked window.
			string directory = Path.GetDirectoryName(path);
			string otherDirectory = Path.GetDirectoryName(otherPath);
			while (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(otherDirectory))
			{
				string segment = Path.GetFileName(directory);
				string otherSegment = Path.GetFileName(otherDirectory);
				if (string.IsNullOrEmpty(segment) || string.IsNullOrEmpty(otherSegment))
				{
					break;
				}

				label = segment + "/" + label;
				if (!string.Equals(segment, otherSegment, StringComparison.OrdinalIgnoreCase))
				{
					return label;
				}

				directory = Path.GetDirectoryName(directory);
				otherDirectory = Path.GetDirectoryName(otherDirectory);
			}

			return path;
		}

		private void RefreshDeviceControls()
		{
			IReadOnlyList<ConnectedPlayer> players = _deviceSource.ConnectedPlayers;
			int? selected = _deviceSource.PlayerId ?? _selectedPlayerId;
			ConnectedPlayer selectedPlayer = null;
			foreach (ConnectedPlayer player in players)
			{
				if (selected == player.playerId)
				{
					selectedPlayer = player;
					break;
				}
			}

			bool active = _deviceSource.PlayerId.HasValue;
			if (!active && selectedPlayer == null)
			{
				_selectedPlayerId = null;
			}

			string label = selectedPlayer != null ? PlayerLabel(selectedPlayer)
				: active ? _deviceSource.PlayerName : "Select player";
			_playerMenu.text = (string.IsNullOrEmpty(label) ? "Select player" : label) + " ▾";
			_playerMenu.tooltip = selectedPlayer != null || active ? label :
				"Attach a Development Build via the Unity Profiler (or build with Autoconnect Profiler), then select it.";
			_playerMenu.SetEnabled(!active);
			_connectButton.text = active ? "Disconnect" : "Connect";
			_connectButton.SetEnabled(active || selectedPlayer != null);

			string status = _deviceSource.Status;
			bool streaming = status == "Streaming";
			_sourceStatus.EnableInClassList("lvw-offline", !streaming);
			bool error = status != "Not connected" && status != "Disconnected" && status != "Waiting for device" && !streaming;
			_sourceStatus.EnableInClassList("lvw-source-error", error);
			string shortStatus = status.StartsWith("No response", StringComparison.Ordinal) ? "No response" : status;
			if (_deviceSource.MissedCount > 0 || _deviceSource.CaptureDroppedCount > 0 ||
				_deviceSource.TruncatedCount > 0)
			{
				_sourceStatus.EnableInClassList("lvw-source-warning", !error);
				shortStatus += " · incomplete";
			}

			string owner = _deviceSource.PlayerName;
			if (!active && !string.IsNullOrEmpty(owner))
			{
				shortStatus = $"{shortStatus} · from {owner}";
			}

			SetSourceStatus(shortStatus, $"{status}\n{DeviceSummary()}");
		}

		private void SetSourceStatus(string text, string tooltip)
		{
			_sourceStatusText.text = text;
			_sourceStatusText.tooltip = tooltip;
			_sourceStatus.tooltip = tooltip;
		}

		private string EmptySourceHint()
		{
			switch (_source)
			{
				case SourceKind.File:
					if (_fileLoad != null)
					{
						return "Loading log file…";
					}

					if (!string.IsNullOrEmpty(_fileError))
					{
						return $"Import failed: {_fileError}";
					}

					return _fileResult != null || !string.IsNullOrEmpty(_filePath)
						? "No imported logs in this view. The original file is unchanged."
						: "Open a log file to inspect its entries.";
				case SourceKind.Device:
					if (_deviceSource.PlayerId.HasValue)
					{
						return "Waiting for logs from the selected device.";
					}

					return _deviceSource.Status == "Not connected"
						? "Attach a Development Build via Unity Profiler or Autoconnect Profiler, then select it and click Connect."
						: $"{_deviceSource.Status}. Attach a Development Build via Unity Profiler, then select it and click Connect.";
				default:
					return "No logs captured yet. Enter Play mode and log through DTech.Logging.Logger.";
			}
		}

		private void UpdateEmptyHint()
		{
			if (_emptyHint == null)
			{
				return;
			}

			_emptyHint.text = _snapshot.Count == 0 ? EmptySourceHint() : "No logs match the current filters.";
			_emptyHint.style.display = _filtered.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
		}

		private void UpdateSourceFooter()
		{
			string text;
			string tooltip;
			switch (_source)
			{
				case SourceKind.File:
					text = _fileResult == null ? "Read-only file view" :
						$"{_fileResult.Entries.Count:N0} imported · {_fileResult.PartialCount:N0} partial · {_fileResult.RawCount:N0} raw";
					if (_fileResult != null && _fileResult.OmittedCount > 0)
					{
						text = $"{_fileResult.OmittedCount:N0} omitted · {text}";
					}

					tooltip = FileSummary();
					break;
				case SourceKind.Device:
					text = $"{_snapshot.Count:N0} / {_buffer.Capacity:N0} buffer";
					long missed = _deviceSource.MissedCount;
					long dropped = _deviceSource.CaptureDroppedCount;
					long truncated = _deviceSource.TruncatedCount;
					if (missed > 0 || dropped > 0 || truncated > 0)
					{
						text = $"{missed:N0} missed · {dropped:N0} dropped · {truncated:N0} clipped · {text}";
					}
					if (!_deviceSource.PlayerId.HasValue && !string.IsNullOrEmpty(_deviceSource.PlayerName))
					{
						text = $"Logs from {_deviceSource.PlayerName} · {text}";
					}
					tooltip = DeviceSummary();
					break;
				default:
					text = $"Capturing · {_snapshot.Count:N0} / {_buffer.Capacity:N0} buffer";
					tooltip = text;
					break;
			}

			_bufferLabel.text = text;
			_bufferLabel.tooltip = tooltip;
		}

		private string FileSummary()
		{
			if (_fileResult == null)
			{
				return "The original log file is not modified.";
			}

			return $"{_filePath}\n{_fileResult.Entries.Count:N0} / {_fileResult.TotalRecords:N0} records imported; " +
				$"{_fileResult.ParsedCount:N0} parsed, {_fileResult.PartialCount:N0} partial, {_fileResult.RawCount:N0} raw, " +
				$"{_fileResult.OmittedCount:N0} omitted.\n{_fileResult.FormatDescription}\n" +
				"Changes to the buffer limit apply to the next import. The original file is unchanged.";
		}

		private string DeviceSummary()
		{
			string name = string.IsNullOrEmpty(_deviceSource.PlayerName) ? "No device selected" : _deviceSource.PlayerName;
			return $"{name}\n{_snapshot.Count:N0} / {_deviceSource.Buffer.Capacity:N0} in editor buffer. " +
				$"{_deviceSource.MissedCount:N0} missed on the device, {_deviceSource.CaptureDroppedCount:N0} dropped by capture, " +
				$"{_deviceSource.TruncatedCount:N0} records clipped.\n" +
				"Enable Device Logging in Logger Settings, then connect a Development Build through Unity.";
		}

		internal string CopyText(in LogEntry entry)
		{
			if (IsFileSource && _fileResult != null && entry.Sequence > 0 &&
				entry.Sequence <= _fileResult.OriginalRecords.Count)
			{
				// File import preserves original record boundaries. The ring assigns sequences
				// starting at one, and never receives additions or resizes after publication.
				return _fileResult.OriginalRecords[(int)entry.Sequence - 1];
			}

			return FormatLog(entry);
		}

		private static string DisplayMetadata(string value)
		{
			return string.IsNullOrEmpty(value) ? "—" : value;
		}

		private static string FormatTime(DateTime time, bool includeDate)
		{
			if (time == default)
			{
				return "—";
			}

			if (!includeDate || time.Date == LogFileImporter.TimeOnlyDate)
			{
				return time.ToString("HH:mm:ss.fff");
			}

			return time.ToString("yyyy-MM-dd HH:mm:ss.fff");
		}

		private static string FormatThread(int threadId)
		{
			return threadId < 0 ? "—" : threadId.ToString();
		}
	}
}

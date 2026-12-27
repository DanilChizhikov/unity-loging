using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DTech.Logging.Editor
{
	internal sealed class LogViewerWindow : EditorWindow
	{
		private const string TreeGuid = "d7a1c88896bf14fedb113e30d45f3b78";
		private const string StyleGuid = "5dfc711676c9d43909df7412f45ae52b";

		private static readonly LogLevel[] _displayLevels =
		{
			LogLevel.Trace,
			LogLevel.Debug,
			LogLevel.Information,
			LogLevel.Warning,
			LogLevel.Error,
			LogLevel.Critical,
		};

		private static readonly Color _defaultPillColor = new Color(0f, 0f, 0f, 0.25f);

		private sealed class RowElements
		{
			public VisualElement Stripe;
			public Label Time;
			public Label Frame;
			public Label Tag;
			public Label Message;
		}

		private LogViewerSettings _settings;
		private EditorLogBuffer _buffer = EditorLogBuffer.Shared;

		private ListView _list;
		private Label _detailLabel;
		private Label _footerLabel;
		private Label _emptyHint;
		private ToolbarToggle _autoScrollToggle;

		private readonly Dictionary<LogLevel, ToolbarToggle> _levelToggles = new Dictionary<LogLevel, ToolbarToggle>();
		private readonly HashSet<LogLevel> _enabledLevels = new HashSet<LogLevel>(_displayLevels);

		private readonly List<LogEntry> _snapshot = new List<LogEntry>();
		private readonly List<LogEntry> _filtered = new List<LogEntry>();
		private readonly List<int> _selection = new List<int>(1);

		private string _search = string.Empty;
		private string _tagFilter;
		private bool _autoScroll = true;
		private bool _monospaceActive;
		private int _lastVersion = -1;

		private static Font _monospaceFont;

		[MenuItem("Tools/DTech/Logger/Viewer")]
		private static void Open()
		{
			LogViewerWindow window = GetWindow<LogViewerWindow>();
			window.titleContent = new GUIContent("Log Viewer");
			window.minSize = new Vector2(480f, 240f);
			window.Show();
		}

		private void OnEnable()
		{
			EditorApplication.update += OnUpdate;
			LogViewerSettingsProvider.SettingsChanged += SyncSettings;
		}

		private void OnDisable()
		{
			EditorApplication.update -= OnUpdate;
			LogViewerSettingsProvider.SettingsChanged -= SyncSettings;
		}

		public void CreateGUI()
		{
			_list = null;
			LogViewerSettings settings = LogViewerSettingsProvider.GetOrCreate();
			LogViewerSettingsProvider.ApplySettings(EditorLogBuffer.Shared, settings);
			BuildGUI(EditorLogBuffer.Shared, settings);
		}

		internal void BuildGUI(EditorLogBuffer buffer, LogViewerSettings settings)
		{
			rootVisualElement.Clear();
			_levelToggles.Clear();
			_list = null;
			_buffer = buffer;
			_settings = settings;
			_autoScroll = _settings.AutoScroll;
			_monospaceActive = _settings.UseMonospaceFont;

			var tree = LoadWindowAsset<VisualTreeAsset>(TreeGuid);
			if (tree == null)
			{
				rootVisualElement.Add(new Label("LogViewerWindow.uxml not found in the package."));
				return;
			}

			tree.CloneTree(rootVisualElement);

			var styles = LoadWindowAsset<StyleSheet>(StyleGuid);
			if (styles != null && !rootVisualElement.styleSheets.Contains(styles))
			{
				rootVisualElement.styleSheets.Add(styles);
			}

			BuildSplitView();
			BuildToolbar();
			BuildList();

			_detailLabel = rootVisualElement.Q<Label>("detail-label");
			_footerLabel = rootVisualElement.Q<Label>("footer-label");
			_emptyHint = rootVisualElement.Q<Label>("empty-hint");

			_footerLabel.enableRichText = false;
			_detailLabel.enableRichText = false;
			_detailLabel.selection.isSelectable = true;
			ApplyFont(_detailLabel);

			_lastVersion = -1;
			OnUpdate();
		}

		private void BuildSplitView()
		{
			VisualElement content = rootVisualElement.Q<VisualElement>("content");
			VisualElement listHost = rootVisualElement.Q<VisualElement>("list-host");
			ScrollView detail = rootVisualElement.Q<ScrollView>("detail");

			var splitView = new TwoPaneSplitView(1, 150f, TwoPaneSplitViewOrientation.Vertical);
			splitView.AddToClassList("lvw-splitter");
			splitView.Add(listHost);
			splitView.Add(detail);
			content.Add(splitView);
		}

		private static T LoadWindowAsset<T>(string guid) where T : UnityEngine.Object
		{
			string path = AssetDatabase.GUIDToAssetPath(guid);
			return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<T>(path);
		}

		private void BuildToolbar()
		{
			rootVisualElement.Q<ToolbarButton>("btn-clear").clicked += () =>
			{
				_buffer.Clear();
			};

			_autoScrollToggle = rootVisualElement.Q<ToolbarToggle>("tgl-autoscroll");
			_autoScrollToggle.SetValueWithoutNotify(_autoScroll);
			_autoScrollToggle.RegisterValueChangedCallback(evt =>
			{
				_autoScroll = evt.newValue;
				_settings.SetAutoScroll(evt.newValue);
				LogViewerSettingsProvider.NotifySettingsChanged();
			});

			VisualElement levelHost = rootVisualElement.Q<VisualElement>("level-toggles");
			foreach (LogLevel level in _displayLevels)
			{
				LogLevel captured = level;
				var toggle = new ToolbarToggle
				{
					text = LevelLetter(level),
					tooltip = level.ToString(),
					value = _enabledLevels.Contains(level),
				};
				toggle.AddToClassList("lvw-level-toggle");
				toggle.style.color = _settings.GetLevelColor(level);
				toggle.RegisterValueChangedCallback(evt =>
				{
					if (evt.newValue)
					{
						_enabledLevels.Add(captured);
					}
					else
					{
						_enabledLevels.Remove(captured);
					}

					RebuildFiltered(false);
				});

				_levelToggles[level] = toggle;
				levelHost.Add(toggle);
			}

			rootVisualElement.Q<ToolbarButton>("tag-menu").clicked += ShowTagMenu;

			var search = rootVisualElement.Q<ToolbarSearchField>("search-field");
			search.SetValueWithoutNotify(_search);
			search.RegisterValueChangedCallback(evt =>
			{
				_search = evt.newValue ?? string.Empty;
				RebuildFiltered(false);
			});

			rootVisualElement.Q<ToolbarButton>("btn-colors").clicked += () =>
			{
				SettingsService.OpenProjectSettings("Project/DTech/Log Viewer");
			};
		}

		private void BuildList()
		{
			_list = rootVisualElement.Q<ListView>("list");
			_list.itemsSource = _filtered;
			_list.fixedItemHeight = 20f;
			_list.selectionType = SelectionType.Single;
			_list.showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly;
			_list.makeItem = MakeRow;
			_list.bindItem = BindRow;
			_list.selectionChanged += _ => UpdateDetail();
		}

		private VisualElement MakeRow()
		{
			var row = new VisualElement();
			row.AddToClassList("lvw-row");

			var stripe = new VisualElement();
			stripe.AddToClassList("lvw-row-stripe");
			row.Add(stripe);

			var time = new Label();
			time.AddToClassList("lvw-row-time");
			row.Add(time);

			var frame = new Label();
			frame.AddToClassList("lvw-row-frame");
			row.Add(frame);

			var tag = new Label { enableRichText = false };
			tag.AddToClassList("lvw-row-tag");
			row.Add(tag);

			var message = new Label { enableRichText = false };
			message.AddToClassList("lvw-row-msg");
			row.Add(message);

			ApplyFont(time);
			ApplyFont(frame);
			ApplyFont(tag);
			ApplyFont(message);

			row.userData = new RowElements
			{
				Stripe = stripe,
				Time = time,
				Frame = frame,
				Tag = tag,
				Message = message,
			};
			return row;
		}

		private void BindRow(VisualElement element, int index)
		{
			if (index < 0 || index >= _filtered.Count)
			{
				return;
			}

			var refs = (RowElements)element.userData;
			LogEntry entry = _filtered[index];
			Color levelColor = _settings.GetLevelColor(entry.Level);

			refs.Stripe.style.backgroundColor = levelColor;
			refs.Time.text = entry.Time.ToString("HH:mm:ss.fff");
			refs.Frame.text = entry.Frame >= 0 ? entry.Frame.ToString() : "-";
			refs.Tag.text = entry.Tag;
			refs.Message.text = FirstLine(entry.Message);
			refs.Message.style.color = levelColor;

			refs.Tag.style.backgroundColor =
				_settings.TryGetTagColor(entry.Tag, out Color highlight) ? highlight : _defaultPillColor;
		}

		internal void OnUpdate()
		{
			if (_list == null)
			{
				return;
			}

			if (_settings == null)
			{
				SyncSettings();
			}

			int version = _buffer.Version;
			if (version == _lastVersion)
			{
				return;
			}

			_lastVersion = version;
			_buffer.Snapshot(_snapshot);
			RebuildFiltered(_autoScroll);
		}

		private void RebuildFiltered(bool autoScroll)
		{
			if (_list == null)
			{
				return;
			}

			int previousIndex = _list.selectedIndex;
			long selectedSequence = previousIndex >= 0 && previousIndex < _filtered.Count
				? _filtered[previousIndex].Sequence
				: 0;
			int selectedIndex = -1;

			_filtered.Clear();
			for (int i = 0; i < _snapshot.Count; i++)
			{
				LogEntry entry = _snapshot[i];
				if (Passes(entry))
				{
					if (selectedSequence != 0 && entry.Sequence == selectedSequence)
					{
						selectedIndex = _filtered.Count;
					}

					_filtered.Add(entry);
				}
			}

			_list.RefreshItems();
			_selection.Clear();
			if (selectedIndex >= 0)
			{
				_selection.Add(selectedIndex);
			}

			_list.SetSelectionWithoutNotify(_selection);

			if (_emptyHint != null)
			{
				_emptyHint.text = _snapshot.Count == 0
					? "No logs captured yet. Enter Play mode and log through DTech.Logging.Logger."
					: "No logs match the current filters.";
				_emptyHint.style.display = _filtered.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
			}

			if (_footerLabel != null)
			{
				string tagInfo = string.IsNullOrEmpty(_tagFilter) ? string.Empty : $" · tag: {_tagFilter}";
				_footerLabel.text = $"{_filtered.Count} / {_snapshot.Count} shown{tagInfo}";
			}

			if (autoScroll && _filtered.Count > 0)
			{
				_list.ScrollToItem(_filtered.Count - 1);
			}

			UpdateDetail();
		}

		private bool Passes(in LogEntry entry)
		{
			if (!_enabledLevels.Contains(entry.Level))
			{
				return false;
			}

			if (!string.IsNullOrEmpty(_tagFilter) && !string.Equals(entry.Tag, _tagFilter, System.StringComparison.Ordinal))
			{
				return false;
			}

			if (!string.IsNullOrEmpty(_search))
			{
				bool inMessage = entry.Message != null &&
					entry.Message.IndexOf(_search, System.StringComparison.OrdinalIgnoreCase) >= 0;
				bool inTag = entry.Tag != null &&
					entry.Tag.IndexOf(_search, System.StringComparison.OrdinalIgnoreCase) >= 0;
				bool inException = entry.Exception != null &&
					entry.Exception.IndexOf(_search, System.StringComparison.OrdinalIgnoreCase) >= 0;
				if (!inMessage && !inTag && !inException)
				{
					return false;
				}
			}

			return true;
		}

		private void ShowTagMenu()
		{
			var tags = new SortedSet<string>(System.StringComparer.Ordinal);
			for (int i = 0; i < _snapshot.Count; i++)
			{
				string tag = _snapshot[i].Tag;
				if (!string.IsNullOrEmpty(tag))
				{
					tags.Add(tag);
				}
			}

			var menu = new GenericMenu();
			menu.AddItem(new GUIContent("All Tags"), string.IsNullOrEmpty(_tagFilter), () =>
			{
				_tagFilter = null;
				RebuildFiltered(false);
			});
			menu.AddSeparator(string.Empty);

			foreach (string tag in tags)
			{
				string captured = tag;
				menu.AddItem(new GUIContent(tag), string.Equals(_tagFilter, tag, System.StringComparison.Ordinal), () =>
				{
					_tagFilter = captured;
					RebuildFiltered(false);
				});
			}

			menu.ShowAsContext();
		}

		private void UpdateDetail()
		{
			if (_detailLabel == null)
			{
				return;
			}

			int index = _list.selectedIndex;
			if (index < 0 || index >= _filtered.Count)
			{
				_detailLabel.text = string.Empty;
				return;
			}

			LogEntry entry = _filtered[index];
			var sb = new StringBuilder();
			sb.Append(entry.Level.ToString().ToUpperInvariant()).Append("  ").Append(entry.Tag);
			if (!string.IsNullOrEmpty(entry.StateName))
			{
				sb.Append("  <").Append(entry.StateName).Append('>');
			}

			sb.Append('\n').Append(entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
			if (entry.Frame >= 0)
			{
				sb.Append("  frame ").Append(entry.Frame);
			}

			sb.Append("  thread ").Append(entry.ThreadId);

			if (!string.IsNullOrEmpty(entry.Scopes))
			{
				sb.Append('\n').Append(entry.Scopes);
			}

			sb.Append("\n\n").Append(entry.Message);

			if (entry.HasException)
			{
				sb.Append("\n\n").Append(entry.Exception);
			}

			_detailLabel.text = sb.ToString();
		}

		private void OnFocus()
		{
			SyncSettings();
		}

		private void SyncSettings()
		{
			if (_list == null)
			{
				return;
			}

			ApplyViewSettings(LogViewerSettingsProvider.GetOrCreate());
		}

		internal void ApplyViewSettings(LogViewerSettings settings)
		{
			_settings = settings;
			_autoScroll = _settings.AutoScroll;
			_autoScrollToggle.SetValueWithoutNotify(_autoScroll);

			foreach (KeyValuePair<LogLevel, ToolbarToggle> pair in _levelToggles)
			{
				pair.Value.style.color = _settings.GetLevelColor(pair.Key);
			}

			bool monospace = _settings.UseMonospaceFont;
			if (monospace != _monospaceActive)
			{
				_monospaceActive = monospace;
				ApplyFont(_detailLabel);
				_list.Rebuild();
			}
			else
			{
				_list.RefreshItems();
			}
		}

		private static Font GetMonospaceFont()
		{
			if (_monospaceFont == null)
			{
				_monospaceFont = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;
				if (_monospaceFont == null)
				{
					_monospaceFont = Font.CreateDynamicFontFromOSFont(new[] { "Menlo", "Consolas", "Courier New" }, 12);
				}
			}

			return _monospaceFont;
		}

		private void ApplyFont(VisualElement element)
		{
			if (_monospaceActive)
			{
				element.style.unityFontDefinition = new StyleFontDefinition(GetMonospaceFont());
			}
			else
			{
				element.style.unityFontDefinition = StyleKeyword.Null;
			}
		}

		private static string LevelLetter(LogLevel level)
		{
			switch (level)
			{
				case LogLevel.Trace: return "T";
				case LogLevel.Debug: return "D";
				case LogLevel.Information: return "I";
				case LogLevel.Warning: return "W";
				case LogLevel.Error: return "E";
				case LogLevel.Critical: return "C";
				default: return "?";
			}
		}

		private static string FirstLine(string message)
		{
			if (string.IsNullOrEmpty(message))
			{
				return string.Empty;
			}

			int newline = message.IndexOf('\n');
			return newline < 0 ? message : message.Substring(0, newline);
		}
	}
}

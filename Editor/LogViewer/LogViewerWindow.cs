using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DTech.Logging.Editor
{
	internal sealed partial class LogViewerWindow : EditorWindow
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

		private const float CompactWidth = 670f;
		private const float PopupWidth = 216f;
		private const float PopupHeight = 222f;
		private const float FilePopupHeight = 252f;

		private sealed class RowElements
		{
			public VisualElement Dot;
			public Label Time;
			public Label Level;
			public Label Tag;
			public Label Message;
		}

		private LogViewerSettings _settings;
		private EditorLogBuffer _buffer = EditorLogBuffer.Shared;

		private ListView _list;
		private VisualElement _viewRoot;
		private VisualElement _detailContent;
		private Label _detailEmpty;
		private Label _detailLevel;
		private Label _detailTag;
		private Label _detailTime;
		private Label _detailThread;
		private Label _detailState;
		private Label _detailScope;
		private Label _detailLabel;
		private Label _detailException;
		private VisualElement _scopeSection;
		private VisualElement _exceptionSection;
		private ToolbarButton _copyButton;
		private Label _bufferLabel;
		private Label _footerLabel;
		private Label _emptyHint;
		private ToolbarToggle _autoScrollToggle;

		private VisualElement _levelOverlay;
		private VisualElement _levelPopup;
		private ToolbarButton _levelMenu;
		private ToolbarButton _tagMenu;
		private bool _levelPopupOpen;
		private VisualElement _rawLevelOption;
		private readonly Dictionary<LogLevel, Toggle> _levelToggles = new Dictionary<LogLevel, Toggle>();
		private readonly Dictionary<LogLevel, Label> _levelCounts = new Dictionary<LogLevel, Label>();
		private readonly Dictionary<LogLevel, VisualElement> _levelDots = new Dictionary<LogLevel, VisualElement>();
		private readonly int[] _counts = new int[(int)LogLevel.Critical + 1];
		private readonly Color[] _levelDisplayColors = new Color[(int)LogLevel.Critical + 1];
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
			ReleaseSources();
			_list = null;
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
			_levelCounts.Clear();
			_levelDots.Clear();
			_levelPopupOpen = false;
			_list = null;
			_editorBuffer = buffer;
			_settings = settings;
			_buffer = BufferForSource();
			_autoScroll = _settings.AutoScroll;
			_monospaceActive = _settings.UseMonospaceFont;

			var tree = LoadWindowAsset<VisualTreeAsset>(TreeGuid);
			if (tree == null)
			{
				rootVisualElement.Add(new Label("LogViewerWindow.uxml not found in the package."));
				return;
			}

			tree.CloneTree(rootVisualElement);
			_viewRoot = rootVisualElement.Q<VisualElement>("root");
			_viewRoot.EnableInClassList("lvw-light", !EditorGUIUtility.isProSkin);
			_viewRoot.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
			// The root may not have a resolved layout until the next editor frame.
			ApplyCompactLayout(position.width, position.height);

			var styles = LoadWindowAsset<StyleSheet>(StyleGuid);
			if (styles != null && !rootVisualElement.styleSheets.Contains(styles))
			{
				rootVisualElement.styleSheets.Add(styles);
			}

			BuildSplitView();
			BuildSourceBar();
			BuildDetail();
			BuildToolbar();
			BuildList();

			_footerLabel = rootVisualElement.Q<Label>("footer-label");
			_bufferLabel = rootVisualElement.Q<Label>("buffer-label");
			_emptyHint = rootVisualElement.Q<Label>("empty-hint");

			_footerLabel.enableRichText = false;
			_tagMenu.enableRichText = false;
			ApplyCompactLayout(position.width, position.height);

			_lastVersion = -1;
			RefreshSourceControls();
			OnUpdate();
		}

		private void BuildSplitView()
		{
			VisualElement content = rootVisualElement.Q<VisualElement>("content");
			VisualElement listHost = rootVisualElement.Q<VisualElement>("list-host");
			VisualElement detail = rootVisualElement.Q<VisualElement>("detail");

			float height = Mathf.Clamp(position.height * 0.34f, 90f, 238f);
			var splitView = new TwoPaneSplitView(1, height, TwoPaneSplitViewOrientation.Vertical);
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
			var clear = rootVisualElement.Q<ToolbarButton>("btn-clear");
			clear.tooltip = "Clear logs from the selected source";
			clear.clicked += ClearActiveSource;

			_autoScrollToggle = rootVisualElement.Q<ToolbarToggle>("tgl-autoscroll");
			_autoScrollToggle.tooltip = "Automatically scroll to new logs";
			_autoScrollToggle.SetValueWithoutNotify(_autoScroll);
			_autoScrollToggle.RegisterValueChangedCallback(evt =>
			{
				_autoScroll = evt.newValue;
				_settings.SetAutoScroll(evt.newValue);
				LogViewerSettingsProvider.NotifySettingsChanged();
			});

			BuildLevelMenu();
			_tagMenu = rootVisualElement.Q<ToolbarButton>("tag-menu");
			_tagMenu.clicked += ShowTagMenu;
			UpdateTagMenu();

			var search = rootVisualElement.Q<ToolbarSearchField>("search-field");
			search.tooltip = "Search logs";
			search.SetValueWithoutNotify(_search);
			search.RegisterValueChangedCallback(evt =>
			{
				_search = evt.newValue ?? string.Empty;
				RebuildFiltered(false);
			});

			var settingsButton = rootVisualElement.Q<ToolbarButton>("btn-colors");
			settingsButton.tooltip = "Log Viewer project settings";
			settingsButton.clicked += () =>
			{
				SettingsService.OpenProjectSettings("Project/DTech/Log Viewer");
			};
		}

		private void BuildLevelMenu()
		{
			_levelMenu = rootVisualElement.Q<ToolbarButton>("level-menu");
			_levelOverlay = rootVisualElement.Q<VisualElement>("level-overlay");
			_levelPopup = rootVisualElement.Q<VisualElement>("level-popup");
			_levelMenu.clicked += ShowLevelMenu;
			_levelOverlay.RegisterCallback<PointerDownEvent>(evt =>
			{
				if (evt.target == _levelOverlay)
				{
					CloseLevelMenu();
					evt.StopPropagation();
				}
			});
			_viewRoot.RegisterCallback<KeyDownEvent>(evt =>
			{
				if (_levelPopupOpen && evt.keyCode == KeyCode.Escape)
				{
					CloseLevelMenu();
					evt.StopPropagation();
				}
			}, TrickleDown.TrickleDown);
			_levelPopup.RegisterCallback<FocusOutEvent>(evt =>
			{
				if (_levelPopupOpen && ShouldCloseLevelPopup(_levelPopup, evt.relatedTarget))
				{
					CloseLevelMenu(false);
				}
			});

			rootVisualElement.Q<ToolbarButton>("level-all").clicked += () => SetAllLevels(true);
			rootVisualElement.Q<ToolbarButton>("level-none").clicked += () => SetAllLevels(false);

			ScrollView options = rootVisualElement.Q<ScrollView>("level-options");
			foreach (LogLevel level in _allLevels)
			{
				LogLevel captured = level;
				var row = new VisualElement();
				row.AddToClassList("lvw-option");
				if (level == LogLevel.None)
				{
					_rawLevelOption = row;
					row.style.display = IsFileSource ? DisplayStyle.Flex : DisplayStyle.None;
				}

				var toggle = new Toggle { name = $"level-{level}", tooltip = LevelName(level) };
				toggle.AddToClassList("lvw-option-toggle");
				toggle.SetValueWithoutNotify(_enabledLevels.Contains(level));

				// Put the color dot and label inside the input so the entire row is clickable.
				VisualElement input = toggle.Q(className: Toggle.inputUssClassName);
				var dot = new VisualElement { pickingMode = PickingMode.Ignore };
				dot.AddToClassList("lvw-dot");
				input.Add(dot);
				var label = new Label(LevelName(level)) { pickingMode = PickingMode.Ignore };
				label.AddToClassList("lvw-option-name");
				input.Add(label);
				var count = new Label("0") { name = $"level-count-{level}", pickingMode = PickingMode.Ignore };
				count.AddToClassList("lvw-option-count");
				input.Add(count);
				row.Add(toggle);
				options.Add(row);
				_levelToggles.Add(level, toggle);
				_levelDots.Add(level, dot);
				_levelCounts.Add(level, count);
				toggle.RegisterValueChangedCallback(evt => SetLevel(captured, evt.newValue));
			}

			RefreshLevelColors();
			UpdateLevelMenu();
		}

		internal void SetLevel(LogLevel level, bool enabled)
		{
			if (enabled)
			{
				_enabledLevels.Add(level);
			}
			else
			{
				_enabledLevels.Remove(level);
			}

			RebuildFiltered(false);
		}

		internal void SetAllLevels(bool enabled)
		{
			_enabledLevels.Clear();
			if (enabled)
			{
				_enabledLevels.UnionWith(AvailableLevels);
			}

			RebuildFiltered(false);
		}

		private void ShowLevelMenu()
		{
			_levelPopupOpen = true;
			_levelMenu.AddToClassList("lvw-open");
			_levelOverlay.style.display = DisplayStyle.Flex;
			PositionLevelMenu();
			_levelToggles[_displayLevels[0]].Focus();
		}

		internal static bool ShouldCloseLevelPopup(VisualElement popup, Focusable nextFocus)
		{
			return !(nextFocus is VisualElement element) || (element != popup && !popup.Contains(element));
		}

		private void CloseLevelMenu(bool restoreFocus = true)
		{
			_levelPopupOpen = false;
			_levelOverlay.style.display = DisplayStyle.None;
			_levelMenu.RemoveFromClassList("lvw-open");
			if (restoreFocus)
			{
				_levelMenu.Focus();
			}
		}

		private void PositionLevelMenu()
		{
			Vector2 anchor = _viewRoot.WorldToLocal(_levelMenu.worldBound.max);
			float width = _viewRoot.layout.width;
			float height = _viewRoot.layout.height;
			float left = Mathf.Clamp(anchor.x - PopupWidth, 0f, Mathf.Max(0f, width - PopupWidth));
			float top = anchor.y + 5f;
			_levelPopup.style.left = left;
			_levelPopup.style.top = top;
			float popupHeight = IsFileSource ? FilePopupHeight : PopupHeight;
			_levelPopup.style.height = Mathf.Min(popupHeight, Mathf.Max(0f, height - top - 4f));
		}

		private void OnGeometryChanged(GeometryChangedEvent evt)
		{
			ApplyCompactLayout(evt.newRect.width, evt.newRect.height);
			if (_levelPopupOpen)
			{
				PositionLevelMenu();
			}
		}

		private void ApplyCompactLayout(float width, float height)
		{
			bool compact = width < CompactWidth;
			_viewRoot.EnableInClassList("lvw-compact", compact);
			_viewRoot.EnableInClassList("lvw-short", height < 280f);
			UpdateEditorCaptionVisibility(compact);
			if (_autoScrollToggle != null)
			{
				_autoScrollToggle.text = compact ? "Follow" : "Autoscroll";
			}
		}

		private void UpdateLevelMenu()
		{
			var selected = new StringBuilder();
			foreach (LogLevel level in _allLevels)
			{
				bool enabled = _enabledLevels.Contains(level);
				_levelToggles[level].SetValueWithoutNotify(enabled);
				_levelCounts[level].text = _counts[(int)level].ToString();
				if (enabled && (level != LogLevel.None || IsFileSource))
				{
					if (selected.Length != 0)
					{
						selected.Append(", ");
					}
					selected.Append(LevelName(level));
				}
			}

			int count = _enabledLevels.Count;
			string title = count == AvailableLevels.Length ? "All levels"
				: count == 0 ? "No levels" : count == 1 ? selected.ToString() : $"{count} levels";
			_levelMenu.text = title + " ▾";
			_levelMenu.tooltip = selected.Length == 0 ? "No levels selected" : selected.ToString();
		}

		private void RefreshLevelColors()
		{
			foreach (LogLevel level in _allLevels)
			{
				Color configured = level == LogLevel.None ? LogViewerSettings.DefaultLevelColor(LogLevel.Trace)
					: _settings.GetLevelColor(level);
				Color color = ResolveLevelColor(level, configured, !EditorGUIUtility.isProSkin);
				_levelDisplayColors[(int)level] = color;
				_levelDots[level].style.backgroundColor = color;
				_levelCounts[level].style.color = color;
			}
		}

		private void UpdateTagMenu()
		{
			bool allTags = string.IsNullOrEmpty(_tagFilter);
			string name = allTags ? "All tags" : LiteralTagMenuLabel(_tagFilter);
			if (!allTags && string.Equals(name, "All tags", System.StringComparison.OrdinalIgnoreCase))
			{
				name = "Tag: " + name;
			}

			_tagMenu.text = name + " ▾";
			_tagMenu.tooltip = allTags ? "All tags" : _tagFilter;
		}

		private void BuildList()
		{
			_list = rootVisualElement.Q<ListView>("list");
			_list.itemsSource = _filtered;
			_list.fixedItemHeight = 28f;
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
			row.AddToClassList("lvw-grid");

			var time = new Label();
			time.AddToClassList("lvw-col-time");
			time.AddToClassList("lvw-row-time");
			row.Add(time);

			var severity = new VisualElement();
			severity.AddToClassList("lvw-col-level");
			severity.AddToClassList("lvw-level-cell");
			var dot = new VisualElement();
			dot.AddToClassList("lvw-dot");
			severity.Add(dot);
			var level = new Label();
			level.AddToClassList("lvw-row-level");
			severity.Add(level);
			row.Add(severity);

			var tagCell = new VisualElement();
			tagCell.AddToClassList("lvw-col-tag");
			tagCell.AddToClassList("lvw-tag-cell");
			var tag = new Label { enableRichText = false };
			tag.AddToClassList("lvw-row-tag");
			tagCell.Add(tag);
			row.Add(tagCell);

			var message = new Label { enableRichText = false };
			message.AddToClassList("lvw-col-msg");
			message.AddToClassList("lvw-row-msg");
			row.Add(message);

			ApplyFont(time);
			ApplyFont(level);
			ApplyFont(tag);
			ApplyFont(message);

			row.userData = new RowElements
			{
				Dot = dot,
				Time = time,
				Level = level,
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
			Color levelColor = LevelColor(entry.Level);

			refs.Dot.style.backgroundColor = levelColor;
			refs.Time.text = FormatTime(entry.Time, false);
			refs.Level.text = LevelName(entry.Level);
			refs.Level.style.color = levelColor;
			refs.Tag.text = DisplayMetadata(entry.Tag);
			refs.Tag.tooltip = entry.Tag;
			refs.Message.text = FirstLine(entry.Message);
			refs.Message.style.color = levelColor;

			if (_settings.TryGetTagColor(entry.Tag, out Color highlight))
			{
				refs.Tag.style.backgroundColor = highlight;
				refs.Tag.style.color = ContrastingTagText(highlight);
			}
			else
			{
				refs.Tag.style.backgroundColor = StyleKeyword.Null;
				refs.Tag.style.color = StyleKeyword.Null;
			}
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

			PollSources();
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
			long selectedSequence = _selectionOverride ?? (previousIndex >= 0 && previousIndex < _filtered.Count
				? _filtered[previousIndex].Sequence
				: 0);
			_selectionOverride = null;
			int selectedIndex = -1;

			_filtered.Clear();
			System.Array.Clear(_counts, 0, _counts.Length);
			for (int i = 0; i < _snapshot.Count; i++)
			{
				LogEntry entry = _snapshot[i];
				int level = (int)entry.Level;
				if (level >= 0 && level < _counts.Length)
				{
					_counts[level]++;
				}

				if (Passes(entry))
				{
					if (selectedSequence != 0 && entry.Sequence == selectedSequence)
					{
						selectedIndex = _filtered.Count;
					}

					_filtered.Add(entry);
				}
			}

			UpdateLevelMenu();
			_list.RefreshItems();
			_selection.Clear();
			if (selectedIndex >= 0)
			{
				_selection.Add(selectedIndex);
			}

			_list.SetSelectionWithoutNotify(_selection);

			UpdateEmptyHint();

			if (_footerLabel != null)
			{
				string tagInfo = string.IsNullOrEmpty(_tagFilter) ? string.Empty : $" · tag: {_tagFilter}";
				_footerLabel.text = $"{_filtered.Count} / {_snapshot.Count} shown{tagInfo}";
				UpdateSourceFooter();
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
				UpdateTagMenu();
				RebuildFiltered(false);
			});
			menu.AddSeparator(string.Empty);

			foreach (KeyValuePair<string, string> item in BuildTagMenuItems(tags))
			{
				string captured = item.Key;
				menu.AddItem(new GUIContent(item.Value, captured),
					string.Equals(_tagFilter, captured, System.StringComparison.Ordinal), () =>
				{
					_tagFilter = captured;
					UpdateTagMenu();
					RebuildFiltered(false);
				});
			}

			menu.DropDown(_tagMenu.worldBound);
		}

		internal static IReadOnlyList<KeyValuePair<string, string>> BuildTagMenuItems(IEnumerable<string> tags)
		{
			var items = new List<KeyValuePair<string, string>>();
			var usedLabels = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "All Tags" };
			int suffix = 0;
			foreach (string tag in tags)
			{
				if (string.IsNullOrEmpty(tag))
				{
					continue;
				}

				string baseLabel = LiteralTagMenuLabel(tag);
				if (string.Equals(baseLabel, "All Tags", System.StringComparison.OrdinalIgnoreCase))
				{
					baseLabel = "Tag: " + baseLabel;
				}

				string label = baseLabel;
				while (!usedLabels.Add(label))
				{
					label = $"{baseLabel} · {++suffix}";
				}

				items.Add(new KeyValuePair<string, string>(tag, label));
			}

			return items;
		}

		private static string LiteralTagMenuLabel(string tag)
		{
			// GenericMenu interprets '/' as a submenu, not literal text. Escape display-only
			// characters and keep the original string for filtering and the tooltip.
			var label = new StringBuilder(tag.Length);
			for (int i = 0; i < tag.Length; i++)
			{
				char character = tag[i];
				if (character == '/')
				{
					label.Append('∕');
				}
				else if (char.IsControl(character))
				{
					label.Append("\\u").Append(((int)character).ToString("X4"));
				}
				else if (character == ' ' && (i == 0 || i == tag.Length - 1))
				{
					label.Append('␠');
				}
				else
				{
					label.Append(character);
				}
			}

			return label.ToString();
		}

		private void BuildDetail()
		{
			_detailContent = rootVisualElement.Q<VisualElement>("detail-content");
			_detailEmpty = rootVisualElement.Q<Label>("detail-empty");
			_scopeSection = rootVisualElement.Q<VisualElement>("detail-scope-section");
			_exceptionSection = rootVisualElement.Q<VisualElement>("detail-exception-section");
			_detailLevel = DetailLabel("detail-level");
			_detailTag = DetailLabel("detail-tag");
			_detailTime = DetailLabel("detail-time");
			_detailThread = DetailLabel("detail-thread");
			_detailState = DetailLabel("detail-state");
			_detailScope = DetailLabel("detail-scope");
			_detailLabel = DetailLabel("detail-label");
			_detailException = DetailLabel("detail-exception");
			ApplyDetailFont();

			_copyButton = rootVisualElement.Q<ToolbarButton>("btn-copy");
			_copyButton.tooltip = "Copy the selected log and its metadata";
			_copyButton.clicked += () =>
			{
				int index = _list.selectedIndex;
				if (index >= 0 && index < _filtered.Count)
				{
					EditorGUIUtility.systemCopyBuffer = CopyText(_filtered[index]);
				}
			};
		}

		private Label DetailLabel(string name)
		{
			var label = rootVisualElement.Q<Label>(name);
			label.enableRichText = false;
			label.selection.isSelectable = true;
			return label;
		}

		private void ApplyDetailFont()
		{
			ApplyFont(_detailLevel);
			ApplyFont(_detailTag);
			ApplyFont(_detailTime);
			ApplyFont(_detailThread);
			ApplyFont(_detailState);
			ApplyFont(_detailScope);
			ApplyFont(_detailLabel);
			ApplyFont(_detailException);
		}

		private void UpdateDetail()
		{
			int index = _list.selectedIndex;
			bool selected = index >= 0 && index < _filtered.Count;
			_detailContent.style.display = selected ? DisplayStyle.Flex : DisplayStyle.None;
			_detailEmpty.style.display = selected ? DisplayStyle.None : DisplayStyle.Flex;
			_copyButton.SetEnabled(selected);

			if (!selected)
			{
				_detailLabel.text = string.Empty;
				_detailException.text = string.Empty;
				_detailScope.text = string.Empty;
				return;
			}

			LogEntry entry = _filtered[index];
			_detailLevel.text = LevelName(entry.Level).ToUpperInvariant();
			_detailLevel.style.color = LevelColor(entry.Level);
			_detailTag.text = DisplayMetadata(entry.Tag);
			_detailTime.text = $"Time  {FormatTime(entry.Time, true)}";
			_detailThread.text = $"Thread  {FormatThread(entry.ThreadId)}";
			_detailState.text = $"State  {DisplayMetadata(entry.StateName)}";
			_detailState.style.display = !IsFileSource && string.IsNullOrEmpty(entry.StateName)
				? DisplayStyle.None : DisplayStyle.Flex;
			_scopeSection.style.display = string.IsNullOrEmpty(entry.Scopes) ? DisplayStyle.None : DisplayStyle.Flex;
			_detailScope.text = entry.Scopes;
			_detailLabel.text = entry.Message;
			_exceptionSection.style.display = entry.HasException ? DisplayStyle.Flex : DisplayStyle.None;
			_detailException.text = entry.Exception ?? string.Empty;
			Color error = LevelColor(LogLevel.Error);
			_detailException.style.color = error;
			_detailException.style.borderLeftColor = error;
		}

		internal static string FormatLog(in LogEntry entry)
		{
			var sb = new StringBuilder();
			sb.Append(entry.Level == LogLevel.None ? "RAW" : entry.Level.ToString().ToUpperInvariant())
				.Append("  ").Append(DisplayMetadata(entry.Tag));
			if (!string.IsNullOrEmpty(entry.StateName))
			{
				sb.Append("  <").Append(entry.StateName).Append('>');
			}

			sb.Append('\n').Append(FormatTime(entry.Time, true));
			sb.Append("  thread ").Append(FormatThread(entry.ThreadId));
			if (!string.IsNullOrEmpty(entry.Scopes))
			{
				sb.Append('\n').Append(entry.Scopes);
			}

			sb.Append("\n\n").Append(entry.Message);
			if (entry.HasException)
			{
				sb.Append("\n\n").Append(entry.Exception);
			}

			return sb.ToString();
		}

		private Color LevelColor(LogLevel level)
		{
			int index = (int)level;
			return index >= 0 && index < _levelDisplayColors.Length
				? _levelDisplayColors[index]
				: _levelDisplayColors[(int)LogLevel.Information];
		}

		internal static Color ResolveLevelColor(LogLevel level, Color color, bool light)
		{
			if (light && color == LogViewerSettings.DefaultLevelColor(level))
			{
				// Distinct default light-theme hues mirror the viewer's design.
				switch (level)
				{
					case LogLevel.Trace: color = new Color32(97, 105, 116, 255); break;
					case LogLevel.Debug: color = new Color32(40, 107, 175, 255); break;
					case LogLevel.Warning: color = new Color32(152, 96, 13, 255); break;
					case LogLevel.Error: color = new Color32(171, 57, 52, 255); break;
					case LogLevel.Critical: color = new Color32(170, 53, 107, 255); break;
					default: color = new Color32(53, 67, 82, 255); break;
				}
			}

			Color background = light ? new Color32(244, 244, 245, 255) : new Color32(36, 38, 40, 255);
			Color alternate = light ? new Color32(228, 229, 231, 255) : new Color32(44, 46, 49, 255);
			Color selection = light ? new Color32(214, 229, 244, 255) : new Color32(40, 65, 90, 255);
			Color hover = light ? new Color32(224, 232, 240, 255) : new Color32(60, 66, 73, 255);

			// Preserve the configured color wherever it is legible. Adjust display only,
			// never the serialized settings, to keep text legible on selected/hovered rows.
			if (ReadableOnRows(color, background, alternate, selection, hover))
			{
				return color;
			}

			Color target = light ? Color.black : Color.white;
			float low = 0f;
			float high = 1f;
			for (int i = 0; i < 10; i++)
			{
				float mid = (low + high) * 0.5f;
				if (ReadableOnRows(Color.Lerp(color, target, mid), background, alternate, selection, hover))
				{
					high = mid;
				}
				else
				{
					low = mid;
				}
			}

			return Color.Lerp(color, target, high);
		}

		private static bool ReadableOnRows(Color foreground, Color background, Color alternate, Color selection, Color hover)
		{
			return ContrastRatio(foreground, background) >= 4.5f
				&& ContrastRatio(foreground, alternate) >= 4.5f
				&& ContrastRatio(foreground, selection) >= 4.5f
				&& ContrastRatio(foreground, hover) >= 4.5f;
		}

		internal static float ContrastRatio(Color foreground, Color background)
		{
			float first = RelativeLuminance(Color.Lerp(background, foreground, foreground.a));
			float second = RelativeLuminance(background);
			return (Mathf.Max(first, second) + 0.05f) / (Mathf.Min(first, second) + 0.05f);
		}

		private static float RelativeLuminance(Color color)
		{
			Color linear = color.linear;
			return linear.r * 0.2126f + linear.g * 0.7152f + linear.b * 0.0722f;
		}

		private static Color ContrastingTagText(Color background)
		{
			Color panel = EditorGUIUtility.isProSkin ? new Color(0.14f, 0.15f, 0.16f)
				: new Color(0.96f, 0.96f, 0.96f);
			Color blended = Color.Lerp(panel, background, background.a).linear;
			float luminance = blended.r * 0.2126f + blended.g * 0.7152f + blended.b * 0.0722f;
			return luminance > 0.179f ? Color.black : Color.white;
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
			_deviceSource?.Buffer.SetCapacity(settings.MaxBufferSize);
			_autoScroll = _settings.AutoScroll;
			_autoScrollToggle.SetValueWithoutNotify(_autoScroll);

			_viewRoot.EnableInClassList("lvw-light", !EditorGUIUtility.isProSkin);
			RefreshLevelColors();

			bool monospace = _settings.UseMonospaceFont;
			if (monospace != _monospaceActive)
			{
				_monospaceActive = monospace;
				ApplyDetailFont();
				_list.Rebuild();
			}
			else
			{
				_list.RefreshItems();
			}

			UpdateDetail();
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

		private static string LevelName(LogLevel level)
		{
			switch (level)
			{
				case LogLevel.None: return "Raw";
				case LogLevel.Trace: return "Trace";
				case LogLevel.Debug: return "Debug";
				case LogLevel.Information: return "Info";
				case LogLevel.Warning: return "Warning";
				case LogLevel.Error: return "Error";
				case LogLevel.Critical: return "Critical";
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

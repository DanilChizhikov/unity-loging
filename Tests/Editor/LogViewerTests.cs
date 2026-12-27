using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Threading.Tasks;
using DTech.Logging.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DTech.Logging.Tests
{
	internal sealed class LogViewerTests
	{
		private EditorLogBuffer _buffer;
		private LogViewerSettings _settings;
		private LogViewerWindow _window;
		private readonly List<LogEntry> _snapshot = new List<LogEntry>();

		[SetUp]
		public void SetUp()
		{
			_buffer = new EditorLogBuffer(EditorLogBuffer.MinCapacity);
			_settings = ScriptableObject.CreateInstance<LogViewerSettings>();
		}

		[TearDown]
		public void TearDown()
		{
			if (_window != null)
			{
				Object.DestroyImmediate(_window);
			}

			Object.DestroyImmediate(_settings);
		}

		[Test]
		public void Buffer_PreservesNewestEntriesAndUniqueIdentityAcrossResizeAndClear()
		{
			for (int i = 0; i < 20; i++)
			{
				_buffer.Add(Entry(i.ToString()));
			}

			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot.Count, Is.EqualTo(EditorLogBuffer.MinCapacity));
			Assert.That(_snapshot[0].Message, Is.EqualTo("4"));
			long sequence = _snapshot[15].Sequence;
			_buffer.SetCapacity(32);
			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot[15].Sequence, Is.EqualTo(sequence));
			_buffer.Clear();
			_buffer.Add(Entry("new"));
			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot.Count, Is.EqualTo(1));
			Assert.That(_snapshot[0].Sequence, Is.GreaterThan(sequence));
		}

		[Test]
		public void Buffer_AssignsUniqueSequenceUnderConcurrentWrites()
		{
			_buffer.SetCapacity(128);
			Parallel.For(0, 128, i => _buffer.Add(Entry(i.ToString())));
			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot.Count, Is.EqualTo(128));
			for (int i = 1; i < _snapshot.Count; i++)
			{
				Assert.That(_snapshot[i].Sequence, Is.EqualTo(_snapshot[i - 1].Sequence + 1));
			}
		}

		[Test]
		public void BufferCapacity_IsDelayedAndClampedBeforeResize()
		{
			FieldInfo capacityField = typeof(LogViewerSettings).GetField("_maxBufferSize",
				BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(Attribute.IsDefined(capacityField, typeof(DelayedAttribute)), Is.True);
			SetSetting("_maxBufferSize", int.MinValue);
			Assert.That(_settings.MaxBufferSize, Is.EqualTo(EditorLogBuffer.MinCapacity));
			SetSetting("_maxBufferSize", 20000);
			Assert.That(_settings.MaxBufferSize, Is.EqualTo(20000));
			SetSetting("_maxBufferSize", int.MaxValue);
			Assert.That(_settings.MaxBufferSize, Is.EqualTo(EditorLogBuffer.MaxCapacity));
		}

		[Test]
		public void BufferCapacity_ClampsConstructorAndResizeBeforeAllocating()
		{
			var buffer = new EditorLogBuffer(int.MaxValue);
			Assert.That(buffer.Capacity, Is.EqualTo(EditorLogBuffer.MaxCapacity));
			buffer.Add(Entry("retained"));
			buffer.SetCapacity(int.MinValue);
			Assert.That(buffer.Capacity, Is.EqualTo(EditorLogBuffer.MinCapacity));
			buffer.SetCapacity(int.MaxValue);
			Assert.That(buffer.Capacity, Is.EqualTo(EditorLogBuffer.MaxCapacity));
			buffer.Snapshot(_snapshot);
			Assert.That(_snapshot.Count, Is.EqualTo(1));
			Assert.That(_snapshot[0].Message, Is.EqualTo("retained"));
			Assert.That(new EditorLogBuffer(int.MinValue).Capacity, Is.EqualTo(EditorLogBuffer.MinCapacity));
		}

		[Test]
		public void BufferCapacity_InvalidPersistedSettingIsSafeWithoutOpeningInspector()
		{
			SetSetting("_maxBufferSize", int.MaxValue);
			var originalValue = new SerializedObject(_settings).FindProperty("_maxBufferSize");
			Assert.That(originalValue.intValue, Is.EqualTo(int.MaxValue));
			LogViewerSettingsProvider.ApplySettings(_buffer, _settings);
			Assert.That(_buffer.Capacity, Is.EqualTo(EditorLogBuffer.MaxCapacity));

			SetSetting("_maxBufferSize", int.MinValue);
			LogViewerSettingsProvider.ApplySettings(_buffer, _settings);
			Assert.That(_buffer.Capacity, Is.EqualTo(EditorLogBuffer.MinCapacity));
		}

		[Test]
		public void SettingsProvider_PreservesWrongTypeMainAssetAndCompatibleSubAsset()
		{
			string name = "LogViewerSettingsTest_" + Guid.NewGuid().ToString("N");
			string folder = "Assets/" + name;
			string path = folder + "/LogViewerSettings.asset";
			LogViewerSettings fallback = null;
			AssetDatabase.CreateFolder("Assets", name);
			try
			{
				var unrelated = ScriptableObject.CreateInstance<LoggerSettings>();
				AssetDatabase.CreateAsset(unrelated, path);
				var child = ScriptableObject.CreateInstance<LogViewerSettings>();
				AssetDatabase.AddObjectToAsset(child, unrelated);
				AssetDatabase.SaveAssetIfDirty(unrelated);
				string guid = AssetDatabase.AssetPathToGUID(path);
				byte[] original = File.ReadAllBytes(path);

				fallback = LogViewerSettingsProvider.LoadOrCreateAtPath(path, out string warning);
				Assert.That(fallback, Is.Not.Null);
				Assert.That(EditorUtility.IsPersistent(fallback), Is.False);
				Assert.That(fallback.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
				Assert.That(warning, Does.Contain("Existing files were preserved").And.Contains(path));
				fallback.SetAutoScroll(false);
				Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
				Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
				Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.EqualTo(unrelated));
			}
			finally
			{
				if (fallback != null && !EditorUtility.IsPersistent(fallback))
				{
					Object.DestroyImmediate(fallback);
				}

				AssetDatabase.DeleteAsset(folder);
			}
		}

		[Test]
		public void SettingsProvider_PreservesUnimportedFileAndCreatesOnlyAnUnoccupiedAsset()
		{
			string name = "LogViewerSettingsTest_" + Guid.NewGuid().ToString("N");
			string folder = "Assets/" + name;
			string occupied = folder + "/unimported.asset";
			string available = folder + "/created.asset";
			LogViewerSettings fallback = null;
			AssetDatabase.CreateFolder("Assets", name);
			try
			{
				const string marker = "unimported fixture; not a Unity asset";
				File.WriteAllText(occupied, marker);
				fallback = LogViewerSettingsProvider.LoadOrCreateAtPath(occupied, out string warning);
				Assert.That(EditorUtility.IsPersistent(fallback), Is.False);
				Assert.That(warning, Does.Contain("Existing files were preserved"));
				Assert.That(File.ReadAllText(occupied), Is.EqualTo(marker));

				File.Delete(occupied);
				LogViewerSettings created = LogViewerSettingsProvider.LoadOrCreateAtPath(available, out warning);
				Assert.That(warning, Is.Null);
				Assert.That(EditorUtility.IsPersistent(created), Is.True);
				Assert.That(AssetDatabase.LoadMainAssetAtPath(available), Is.EqualTo(created));
			}
			finally
			{
				if (fallback != null && !EditorUtility.IsPersistent(fallback))
				{
					Object.DestroyImmediate(fallback);
				}

				if (File.Exists(occupied))
				{
					File.Delete(occupied);
				}

				AssetDatabase.DeleteAsset(folder);
			}
		}

		[Test]
		public void PrepareForPlay_UsesCurrentSettingsWithoutAnOpenWindow()
		{
			SetSetting("_maxBufferSize", EditorLogBuffer.MinCapacity);
			SetSetting("_clearOnPlay", false);
			_buffer.SetCapacity(64);
			for (int i = 0; i < 20; i++)
			{
				_buffer.Add(Entry(i.ToString()));
			}

			LogViewerSettingsProvider.PrepareForPlay(_buffer, _settings);
			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot.Count, Is.EqualTo(EditorLogBuffer.MinCapacity));
			Assert.That(_snapshot[0].Message, Is.EqualTo("4"));
			SetSetting("_clearOnPlay", true);
			LogViewerSettingsProvider.PrepareForPlay(_buffer, _settings);
			_buffer.Snapshot(_snapshot);
			Assert.That(_snapshot, Is.Empty);
		}

		[Test]
		public void Viewer_PreservesSelectionByIdentityUntilEntryIsEvicted()
		{
			for (int i = 0; i < EditorLogBuffer.MinCapacity; i++)
			{
				_buffer.Add(Entry(i.ToString()));
			}

			OpenViewer();
			ListView list = _window.rootVisualElement.Q<ListView>("list");
			list.selectedIndex = 1;
			Label detail = _window.rootVisualElement.Q<Label>("detail-label");
			Assert.That(detail.text, Is.EqualTo("1"));
			_buffer.Add(Entry("new"));
			_window.OnUpdate();
			Assert.That(list.selectedIndex, Is.EqualTo(0));
			Assert.That(detail.text, Is.EqualTo("1"));
			_buffer.Add(Entry("newer"));
			_window.OnUpdate();
			Assert.That(list.selectedIndex, Is.EqualTo(-1));
			Assert.That(detail.text, Is.Empty);
		}

		[Test]
		public void Viewer_FilterHidingSelectionClearsDetailAndShowsCorrectEmptyState()
		{
			_buffer.Add(Entry("visible"));
			_buffer.Add(Entry("selected"));
			OpenViewer();
			ListView list = _window.rootVisualElement.Q<ListView>("list");
			list.selectedIndex = 1;
			SetSearch("visible");
			Assert.That(list.selectedIndex, Is.EqualTo(-1));
			Assert.That(_window.rootVisualElement.Q<Label>("detail-label").text, Is.Empty);
			SetSearch("no match");
			Label hint = _window.rootVisualElement.Q<Label>("empty-hint");
			Assert.That(hint.text, Is.EqualTo("No logs match the current filters."));
			_buffer.Clear();
			_window.OnUpdate();
			Assert.That(hint.text, Does.StartWith("No logs captured yet."));
		}

		[Test]
		public void Viewer_ShowsLiteralMessageAndSynchronizesAutoScrollSetting()
		{
			_buffer.Add(Entry("<b>literal</b>"));
			OpenViewer();
			ListView list = _window.rootVisualElement.Q<ListView>("list");
			list.selectedIndex = 0;
			Label detail = _window.rootVisualElement.Q<Label>("detail-label");
			Assert.That(detail.text, Is.EqualTo("<b>literal</b>"));
			Assert.That(detail.enableRichText, Is.False);
			VisualElement row = list.makeItem();
			list.bindItem(row, 0);
			Label message = row.Q<Label>(className: "lvw-row-msg");
			Assert.That(message.text, Is.EqualTo("<b>literal</b>"));
			Assert.That(message.enableRichText, Is.False);
			SetSetting("_autoScroll", false);
			_window.ApplyViewSettings(_settings);
			Assert.That(_window.rootVisualElement.Q<ToolbarToggle>("tgl-autoscroll").value, Is.False);
		}

		[Test]
		public void Viewer_TagMenuLabelsAreLiteralUniqueAndMapToUnchangedTags()
		{
			string[] tags =
			{
				null, "", "All Tags", "Tag: All Tags", "A/B", "A∕B", "A∕B · 1", " ", "\n"
			};
			IReadOnlyList<KeyValuePair<string, string>> items = LogViewerWindow.BuildTagMenuItems(tags);
			Assert.That(items.Count, Is.EqualTo(tags.Length - 2));
			var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "All Tags" };
			for (int i = 0; i < items.Count; i++)
			{
				Assert.That(items[i].Key, Is.EqualTo(tags[i + 2]));
				Assert.That(items[i].Value, Does.Not.Contain("/").And.Not.Contain("\n"));
				Assert.That(labels.Add(items[i].Value), Is.True);
				Assert.That(items[i].Value.Trim(), Is.Not.Empty);
			}

			Assert.That(items[2].Value, Is.EqualTo("A∕B"));
		}

		[Test]
		public void Viewer_MultiselectLevelsAndCountsRemainConsistent()
		{
			_buffer.Add(Entry("info"));
			_buffer.Add(new LogEntry(LogLevel.Warning, "network", "", "", "warning", null, DateTime.Now, 42, 5));
			_buffer.Add(new LogEntry(LogLevel.Error, "network", "", "", "error", "stack", DateTime.Now, 42, 5));
			OpenViewer();
			VisualElement root = _window.rootVisualElement;
			ListView list = root.Q<ListView>("list");
			Assert.That(list.itemsSource.Count, Is.EqualTo(3));
			Assert.That(root.Q<Label>("level-count-Warning").text, Is.EqualTo("1"));
			Assert.That(root.Q<Label>("level-count-Error").text, Is.EqualTo("1"));
			Assert.That(root.Q<Label>("buffer-label").text, Does.Contain("3 / 16"));
			_window.SetAllLevels(false);
			Assert.That(list.itemsSource.Count, Is.Zero);
			Assert.That(root.Q<ToolbarButton>("level-menu").text, Does.StartWith("No levels"));
			_window.SetLevel(LogLevel.Warning, true);
			_window.SetLevel(LogLevel.Error, true);
			Assert.That(list.itemsSource.Count, Is.EqualTo(2));
			Assert.That(root.Q<Toggle>("level-Warning").value, Is.True);
			Assert.That(root.Q<Toggle>("level-Information").value, Is.False);
			Assert.That(root.Q<ToolbarButton>("level-menu").text, Does.StartWith("2 levels"));
			SetSearch("error");
			Assert.That(list.itemsSource.Count, Is.EqualTo(1));
			Assert.That(root.Q<Label>("level-count-Warning").text, Is.EqualTo("1"));
			_window.SetAllLevels(true);
			Assert.That(root.Q<ToolbarButton>("level-menu").text, Does.StartWith("All levels"));
			Assert.That(list.itemsSource.Count, Is.EqualTo(1));
		}

		[Test]
		public void Viewer_DetailsAndCopiedLogContainMetadataWithoutFrame()
		{
			var entry = new LogEntry(LogLevel.Error, "<tag>", "<scope>", "<state>", "message <b>", "exception <i>",
				new DateTime(2026, 12, 27, 10, 11, 12), 42, 5);
			_buffer.Add(entry);
			OpenViewer();
			VisualElement root = _window.rootVisualElement;
			ListView list = root.Q<ListView>("list");
			Assert.That(root.Q<ToolbarButton>("btn-copy").enabledSelf, Is.False);
			list.selectedIndex = 0;
			Assert.That(root.Q<Label>("detail-level").text, Is.EqualTo("ERROR"));
			Assert.That(root.Q<Label>("detail-tag").text, Is.EqualTo("<tag>"));
			Assert.That(root.Q<Label>("detail-thread").text, Does.Contain("5"));
			Assert.That(root.Q<Label>("detail-state").text, Does.Contain("<state>"));
			Assert.That(root.Q<Label>("detail-scope").text, Is.EqualTo("<scope>"));
			Assert.That(root.Q<Label>("detail-exception").text, Is.EqualTo("exception <i>"));
			Assert.That(root.Q<Label>("detail-exception").enableRichText, Is.False);
			Assert.That(root.Q<ToolbarButton>("btn-copy").enabledSelf, Is.True);
			Assert.That(root.Q<Label>("detail-frame"), Is.Null);
			VisualElement row = list.makeItem();
			list.bindItem(row, 0);
			Assert.That(row.Q<Label>(className: "lvw-row-frame"), Is.Null);
			Assert.That(row.Q<Label>(className: "lvw-row-level").text, Is.EqualTo("Error"));
			string copy = LogViewerWindow.FormatLog(entry);
			Assert.That(copy, Does.Contain("<tag>").And.Contains("<state>").And.Contains("<scope>")
				.And.Contains("thread 5").And.Contains("message <b>").And.Contains("exception <i>"));
			Assert.That(copy, Does.Not.Contain("frame"));
			_window.SetAllLevels(false);
			Assert.That(root.Q<ToolbarButton>("btn-copy").enabledSelf, Is.False);
			Assert.That(root.Q<Label>("detail-exception").text, Is.Empty);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void Viewer_LevelTextHasContrastOnNormalAndSelectedRows(bool light)
		{
			Color background = light ? new Color32(244, 244, 245, 255) : new Color32(36, 38, 40, 255);
			Color selected = light ? new Color32(214, 229, 244, 255) : new Color32(40, 65, 90, 255);
			foreach (LogLevel level in Enum.GetValues(typeof(LogLevel)))
			{
				if (level == LogLevel.None)
				{
					continue;
				}

				Color original = _settings.GetLevelColor(level);
				Color display = LogViewerWindow.ResolveLevelColor(level, original, light);
				Assert.That(LogViewerWindow.ContrastRatio(display, background), Is.GreaterThanOrEqualTo(4.5f));
				Assert.That(LogViewerWindow.ContrastRatio(display, selected), Is.GreaterThanOrEqualTo(4.5f));
				Assert.That(_settings.GetLevelColor(level), Is.EqualTo(original));
			}

			if (light)
			{
				Color trace = LogViewerWindow.ResolveLevelColor(LogLevel.Trace, _settings.GetLevelColor(LogLevel.Trace), true);
				Color info = LogViewerWindow.ResolveLevelColor(LogLevel.Information,
					_settings.GetLevelColor(LogLevel.Information), true);
				Assert.That(trace, Is.Not.EqualTo(info));
				Assert.That(info, Is.EqualTo((Color)new Color32(53, 67, 82, 255)));
			}

			Color custom = light ? new Color(0.1f, 0.2f, 0.3f) : new Color(0.9f, 0.9f, 0.9f);
			Assert.That(LogViewerWindow.ResolveLevelColor(LogLevel.Information, custom, light), Is.EqualTo(custom));
		}

		[Test]
		public void Viewer_LevelPopupClosesOnlyWhenFocusLeavesItsChildren()
		{
			var popup = new VisualElement();
			var toggle = new Toggle();
			var action = new Button();
			popup.Add(toggle);
			popup.Add(action);
			Assert.That(LogViewerWindow.ShouldCloseLevelPopup(popup, toggle), Is.False);
			Assert.That(LogViewerWindow.ShouldCloseLevelPopup(popup, action), Is.False);
			Assert.That(LogViewerWindow.ShouldCloseLevelPopup(popup, new Button()), Is.True);
			Assert.That(LogViewerWindow.ShouldCloseLevelPopup(popup, null), Is.True);
		}

		[Test]
		public void Viewer_SwitchingSourcesRestoresIndependentFiltersAndSelection()
		{
			_buffer.Add(Entry("editor selected"));
			OpenViewer();
			VisualElement root = _window.rootVisualElement;
			ListView list = root.Q<ListView>("list");
			SetSearch("editor");
			list.selectedIndex = 0;

			_window.SwitchSource(LogViewerWindow.SourceKind.File);
			Assert.That(root.Q<ToolbarSearchField>("search-field").value, Is.Empty);
			Assert.That(list.selectedIndex, Is.EqualTo(-1));
			Assert.That(list.itemsSource.Count, Is.Zero);
			Assert.That(root.Q<Toggle>("level-None").value, Is.True);

			_window.ApplyImportedFile("sample.log", FileResult());
			Assert.That(list.itemsSource.Count, Is.EqualTo(2));
			_window.SetAllLevels(false);
			_window.SetLevel(LogLevel.None, true);
			list.selectedIndex = 0;
			Assert.That(root.Q<Label>("detail-level").text, Is.EqualTo("RAW"));
			Assert.That(root.Q<Label>("detail-time").text, Is.EqualTo("Time  —"));
			Assert.That(root.Q<Label>("detail-thread").text, Is.EqualTo("Thread  —"));
			Assert.That(root.Q<Label>("detail-tag").text, Is.EqualTo("—"));
			Assert.That(root.Q<Label>("buffer-label").text, Does.Contain("3 omitted").And.Contains("1 raw"));

			_window.SwitchSource(LogViewerWindow.SourceKind.Editor);
			Assert.That(root.Q<ToolbarSearchField>("search-field").value, Is.EqualTo("editor"));
			Assert.That(list.selectedIndex, Is.EqualTo(0));
			Assert.That(root.Q<Label>("detail-label").text, Is.EqualTo("editor selected"));
			Assert.That(root.Q<ToolbarButton>("level-menu").text, Does.StartWith("All levels"));

			_window.SwitchSource(LogViewerWindow.SourceKind.File);
			Assert.That(list.itemsSource.Count, Is.EqualTo(1));
			Assert.That(list.selectedIndex, Is.EqualTo(0));
			Assert.That(root.Q<ToolbarButton>("level-menu").text, Does.StartWith("Raw"));
			Assert.That(_window.CopyText((LogEntry)list.itemsSource[0]), Is.EqualTo("raw line\n"));
		}

		[Test]
		public void Viewer_FileViewShowsTimeOnlyAndCopiesOriginalRecord()
		{
			OpenViewer();
			_window.SwitchSource(LogViewerWindow.SourceKind.File);
			_window.ApplyImportedFile("sample.log", FileResult());
			VisualElement root = _window.rootVisualElement;
			ListView list = root.Q<ListView>("list");
			list.selectedIndex = 1;
			Assert.That(root.Q<Label>("detail-time").text, Is.EqualTo("Time  01:02:03.456"));
			Assert.That(root.Q<Label>("detail-thread").text, Is.EqualTo("Thread  —"));
			Assert.That(_window.CopyText((LogEntry)list.itemsSource[1]),
				Is.EqualTo("[01:02:03.456][INFO] imported message\n"));
			Assert.That(root.Q<Label>("buffer-label").tooltip, Does.Contain("3 omitted")
				.And.Contains("The original file is unchanged"));
			SetSetting("_maxBufferSize", EditorLogBuffer.MinCapacity);
			_window.ApplyViewSettings(_settings);
			Assert.That(list.itemsSource.Count, Is.EqualTo(2));
		}

		[Test]
		public void Viewer_AsyncReplacementFailureAndClearNeverMutateOtherSourcesOrFile()
		{
			string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			string first = Path.Combine(directory, "first.log");
			string second = Path.Combine(directory, "second.log");
			try
			{
				File.WriteAllText(first, "first line");
				File.WriteAllText(second, "second line");
				_buffer.Add(Entry("editor"));
				OpenViewer();
				_window.SwitchSource(LogViewerWindow.SourceKind.File);
				_window.StartFileLoad(first, null, true);
				_window.StartFileLoad(second, null, true);
				WaitForFileLoad();

				VisualElement root = _window.rootVisualElement;
				ListView list = root.Q<ListView>("list");
				Assert.That(list.itemsSource.Count, Is.EqualTo(1));
				Assert.That(((LogEntry)list.itemsSource[0]).Message, Is.EqualTo("second line"));
				Assert.That(root.Q<Label>("file-caption").text, Is.EqualTo("second.log"));

				_window.StartFileLoad(Path.Combine(directory, "missing.log"), null, true);
				Assert.That(root.Q<Label>("file-caption").text, Is.EqualTo("second.log"));
				Assert.That(root.Q<Label>("source-status-text").text, Does.StartWith("Loading missing.log"));
				WaitForFileLoad();
				Assert.That(root.Q<Label>("source-status-text").text, Does.StartWith("Import failed: missing.log"));
				Assert.That(root.Q<Label>("file-caption").text, Is.EqualTo("second.log"));
				Assert.That(list.itemsSource.Count, Is.EqualTo(1));

				_window.ClearActiveSource();
				Assert.That(list.itemsSource.Count, Is.Zero);
				Assert.That(root.Q<Label>("source-status-text").text, Is.EqualTo("View cleared"));
				Assert.That(File.ReadAllText(first), Is.EqualTo("first line"));
				Assert.That(File.ReadAllText(second), Is.EqualTo("second line"));

				_window.SwitchSource(LogViewerWindow.SourceKind.Editor);
				Assert.That(list.itemsSource.Count, Is.EqualTo(1));
				Assert.That(((LogEntry)list.itemsSource[0]).Message, Is.EqualTo("editor"));
			}
			finally
			{
				Directory.Delete(directory, true);
			}
		}

		[Test]
		public void Viewer_EqualFileNamesShowDistinguishingParentSegments()
		{
			string first = Path.Combine(Path.GetTempPath(), "A", "Archive", "same.log");
			string second = Path.Combine(Path.GetTempPath(), "B", "Archive", "same.log");
			Assert.That(LogViewerWindow.FileDisplayLabel(first, second), Is.EqualTo("A/Archive/same.log"));
			Assert.That(LogViewerWindow.FileDisplayLabel(second, first), Is.EqualTo("B/Archive/same.log"));
			Assert.That(LogViewerWindow.FileDisplayLabel(first, first), Is.EqualTo("same.log"));
		}

		[Test]
		public void Viewer_DeviceSourceIsNotAutomaticallySubscribedAndDoesNotMixEditorLogs()
		{
			_buffer.Add(Entry("editor only"));
			OpenViewer();
			_window.SwitchSource(LogViewerWindow.SourceKind.Device);
			VisualElement root = _window.rootVisualElement;
			ListView list = root.Q<ListView>("list");
			Assert.That(list.itemsSource.Count, Is.Zero);
			Assert.That(root.Q<ToolbarButton>("btn-connect").text, Is.EqualTo("Connect"));
			Assert.That(root.Q<ToolbarButton>("btn-connect").enabledSelf, Is.False);
			_window.SwitchSource(LogViewerWindow.SourceKind.Editor);
			Assert.That(list.itemsSource.Count, Is.EqualTo(1));
		}

		[Test]
		public void Viewer_RetainedDeviceProvenanceAndEmptyHintReflectConnectionChanges()
		{
			OpenViewer();
			_window.SwitchSource(LogViewerWindow.SourceKind.Device);
			var source = (DeviceLogSource)typeof(LogViewerWindow)
				.GetField("_deviceSource", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_window);
			VisualElement root = _window.rootVisualElement;
			var playerName = typeof(DeviceLogSource).GetProperty(nameof(DeviceLogSource.PlayerName));
			playerName.SetValue(source, "Old Device");
			source.Buffer.Add(Entry("retained"));
			source.Disconnect();
			_window.OnUpdate();
			Assert.That(root.Q<Label>("buffer-label").text, Does.StartWith("Logs from Old Device"));
			Assert.That(root.Q<Label>("source-status-text").text, Does.Contain("from Old Device"));

			source.Buffer.Clear();
			_window.OnUpdate();
			typeof(DeviceLogSource).GetProperty(nameof(DeviceLogSource.PlayerId)).SetValue(source, 123);
			typeof(DeviceLogSource).GetProperty(nameof(DeviceLogSource.Status)).SetValue(source, "Waiting for device");
			MarkDeviceChanged();
			_window.OnUpdate();
			Assert.That(root.Q<Label>("empty-hint").text, Does.StartWith("Waiting for logs"));

			typeof(DeviceLogSource).GetProperty(nameof(DeviceLogSource.PlayerId)).SetValue(source, null);
			typeof(DeviceLogSource).GetProperty(nameof(DeviceLogSource.Status)).SetValue(source, "No response");
			MarkDeviceChanged();
			_window.OnUpdate();
			Assert.That(root.Q<Label>("empty-hint").text, Does.StartWith("No response"));
		}

		private void MarkDeviceChanged()
		{
			typeof(LogViewerWindow).GetMethod("DeviceSourceChangedHandler",
				BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_window, null);
		}

		private static LogFileImportResult FileResult()
		{
			var entries = new List<LogEntry>
			{
				new LogEntry(LogLevel.None, "", "", "", "raw line", null, default, -1, -1),
				new LogEntry(LogLevel.Information, "", "", "", "imported message", null,
					LogFileImporter.TimeOnlyDate.Add(new TimeSpan(0, 1, 2, 3, 456)), -1, -1),
			};
			var originals = new List<string> { "raw line\n", "[01:02:03.456][INFO] imported message\n" };
			return new LogFileImportResult(entries, originals, 1, 0, 1, 5, "Synthetic file fixture");
		}

		private void WaitForFileLoad()
		{
			FieldInfo field = typeof(LogViewerWindow).GetField("_fileLoad", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(SpinWait.SpinUntil(() =>
			{
				_window.OnUpdate();
				return field.GetValue(_window) == null;
			}, TimeSpan.FromSeconds(5)), Is.True);
		}

		private static LogEntry Entry(string message)
		{
			return new LogEntry(LogLevel.Information, "tag", string.Empty, string.Empty, message, null,
				DateTime.Now, -1, 0);
		}

		private void OpenViewer()
		{
			_window = ScriptableObject.CreateInstance<LogViewerWindow>();
			_window.BuildGUI(_buffer, _settings);
			Assert.That(_window.rootVisualElement.Q<ListView>("list"), Is.Not.Null);
		}

		private void SetSetting(string name, bool value)
		{
			var serialized = new SerializedObject(_settings);
			serialized.FindProperty(name).boolValue = value;
			serialized.ApplyModifiedPropertiesWithoutUndo();
		}

		private void SetSetting(string name, int value)
		{
			var serialized = new SerializedObject(_settings);
			serialized.FindProperty(name).intValue = value;
			serialized.ApplyModifiedPropertiesWithoutUndo();
		}

		private void SetSearch(string value)
		{
			// In a batch test the window is not attached to a native panel, so a
			// ToolbarSearchField value change does not dispatch its UI event.
			typeof(LogViewerWindow).GetField("_search", BindingFlags.Instance | BindingFlags.NonPublic)
				.SetValue(_window, value);
			typeof(LogViewerWindow).GetMethod("RebuildFiltered", BindingFlags.Instance | BindingFlags.NonPublic)
				.Invoke(_window, new object[] { false });
		}
	}
}

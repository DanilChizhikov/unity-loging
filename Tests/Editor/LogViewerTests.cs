using System;
using System.Collections.Generic;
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
			Assert.That(detail.text, Does.EndWith("\n\n1"));
			_buffer.Add(Entry("new"));
			_window.OnUpdate();
			Assert.That(list.selectedIndex, Is.EqualTo(0));
			Assert.That(detail.text, Does.EndWith("\n\n1"));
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
			Assert.That(detail.text, Does.EndWith("<b>literal</b>"));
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

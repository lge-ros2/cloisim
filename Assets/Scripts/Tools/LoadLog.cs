/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.Text;
using UE = UnityEngine;

/// <summary>
/// Collects per-item load logs (one line per mesh, lookup, ...) and prints each section
/// as a single Console message when the model/world import finishes (Flush).
/// Thread-safe: mesh parsing logs from background threads.
/// </summary>
public static class LoadLog
{
	// Lines added outside an import (no Flush follows) are printed in batches of this size.
	private const int MaxLinesPerSection = 200;

	private sealed class Section
	{
		public readonly StringBuilder Text = new();
		public Dictionary<string, int> Repetitions;
		public int Count = 0;
		public UE.LogType Type = UE.LogType.Log;
	}

	private static readonly object _lock = new();
	private static readonly Dictionary<(string category, string model), Section> _sections = new();
	// > 0 while a scope (e.g. a staggered model teardown) collects AddOrLog lines.
	private static int _captureDepth = 0;

	public static void BeginCapture()
	{
		lock (_lock)
		{
			_captureDepth++;
		}
	}

	/// <summary>Ends one capture scope and prints the collected sections once none remain open.</summary>
	public static void EndCapture(string scope)
	{
		List<(string text, UE.LogType type)> messages;
		lock (_lock)
		{
			_captureDepth = System.Math.Max(0, _captureDepth - 1);
			if (_captureDepth > 0)
			{
				return;
			}

			messages = TakeMessagesLocked(scope);
		}

		PrintMessages(messages);
	}

	/// <summary>Drops open capture scopes whose owner stopped without EndCapture (scene reload).</summary>
	public static void ResetCapture()
	{
		List<(string text, UE.LogType type)> messages;
		lock (_lock)
		{
			_captureDepth = 0;
			messages = TakeMessagesLocked(null);
		}

		PrintMessages(messages);
	}

	/// <summary>Collects the line while a capture scope is open; otherwise prints it immediately.</summary>
	public static void AddOrLog(string section, string line, UE.LogType type = UE.LogType.Log)
	{
		string toPrint = null;
		var printType = type;
		lock (_lock)
		{
			if (_captureDepth > 0)
			{
				AddLocked(section, line, type, out toPrint, out printType);
			}
			else
			{
				toPrint = $"[{section}] {line}";
			}
		}

		if (toPrint != null)
		{
			Print(toPrint, printType);
		}
	}

	public static void ForModel(UE.Component owner, string category, string line, UE.LogType type = UE.LogType.Log)
	{
		var helper = owner != null ? owner.GetComponentInParent<SDFormat.Helper.Base>(true) : null;
		var model = helper != null ? helper.RootModel : null;
		// Inactive objects and EditMode imports may not have run the helper's Awake yet.
		if (model == null && owner != null)
		{
			for (var current = owner.transform; current != null; current = current.parent)
			{
				if (current.TryGetComponent<SDFormat.Helper.Model>(out var parent))
					model = parent;
			}
		}
		if (model == null)
		{
			AddOrLog(category, line, type);
			return;
		}

		var modelName = model.name;
		lock (_lock)
		{
			if (_captureDepth > 0)
			{
				AddLocked(category, line, type, out _, out _, modelName);
				return;
			}
		}
		Print($"[{category}] [model={modelName}] {line}", type);
	}

	public static void Add(string section, string line, UE.LogType type = UE.LogType.Log)
	{
		string overflow;
		UE.LogType overflowType;
		lock (_lock)
		{
			AddLocked(section, line, type, out overflow, out overflowType);
		}

		if (overflow != null)
		{
			Print(overflow, overflowType);
		}
	}

	/// <summary>Prints every collected section as one message each and clears them.</summary>
	public static void Flush(string scope)
	{
		List<(string text, UE.LogType type)> messages;
		lock (_lock)
		{
			messages = TakeMessagesLocked(scope);
		}

		PrintMessages(messages);
	}

	private static void AddLocked(
		string section, string line, UE.LogType type,
		out string overflow, out UE.LogType overflowType, string model = null)
	{
		overflow = null;
		overflowType = UE.LogType.Log;

		var key = (section, model);
		if (!_sections.TryGetValue(key, out var entry))
		{
			entry = new Section();
			_sections.Add(key, entry);
		}

		if (model == null)
		{
			entry.Text.Append("\n  ").Append(line);
		}
		else
		{
			entry.Repetitions ??= new Dictionary<string, int>();
			entry.Repetitions.TryGetValue(line, out var count);
			entry.Repetitions[line] = count + 1;
		}
		entry.Count++;
		if (Severity(type) > Severity(entry.Type))
		{
			entry.Type = type;
		}

		if (model == null && entry.Count >= MaxLinesPerSection)
		{
			overflow = Format(section, entry, null);
			overflowType = entry.Type;
			_sections.Remove(key);
		}
	}

	private static List<(string text, UE.LogType type)> TakeMessagesLocked(string scope)
	{
		if (_sections.Count == 0)
		{
			return null;
		}

		var messages = new List<(string, UE.LogType)>(_sections.Count);
		foreach (var item in _sections)
		{
			messages.Add((Format(item.Key.category, item.Value, scope, item.Key.model), item.Value.Type));
		}
		_sections.Clear();
		return messages;
	}

	private static void PrintMessages(List<(string text, UE.LogType type)> messages)
	{
		if (messages == null)
		{
			return;
		}

		foreach (var (text, type) in messages)
		{
			Print(text, type);
		}
	}

	private static int Severity(UE.LogType type)
	{
		switch (type)
		{
			case UE.LogType.Log:
				return 0;
			case UE.LogType.Warning:
				return 1;
			case UE.LogType.Error:
			case UE.LogType.Assert:
			case UE.LogType.Exception:
				return 2;
			default:
				return 1;
		}
	}

	private static void Print(string text, UE.LogType type)
	{
		switch (type)
		{
			case UE.LogType.Log:
				UE.Debug.Log(text);
				break;
			case UE.LogType.Warning:
				UE.Debug.LogWarning(text);
				break;
			case UE.LogType.Error:
			case UE.LogType.Assert:
			case UE.LogType.Exception:
				UE.Debug.LogError(text);
				break;
			default:
				UE.Debug.LogWarning(text);
				break;
		}
	}

	private static string Format(string section, Section entry, string scope, string model = null)
	{
		if (entry.Repetitions != null)
		{
			foreach (var (line, count) in entry.Repetitions)
			{
				entry.Text.Append("\n  ").Append(line);
				if (count > 1)
					entry.Text.Append(" (x").Append(count).Append(')');
			}
		}
		var label = model == null ? $"[{section}]" : $"[{section}] [model={model}]";
		var header = string.IsNullOrEmpty(scope) ? $"{label} {entry.Count}" : $"{label} {entry.Count} for '{scope}'";
		return header + ":" + entry.Text;
	}
}

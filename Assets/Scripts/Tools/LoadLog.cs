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
		public int Count = 0;
		public UE.LogType Type = UE.LogType.Log;
	}

	private static readonly object _lock = new();
	private static readonly Dictionary<string, Section> _sections = new();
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
		lock (_lock)
		{
			_captureDepth = System.Math.Max(0, _captureDepth - 1);
			if (_captureDepth > 0)
			{
				return;
			}
		}

		Flush(scope);
	}

	/// <summary>Drops open capture scopes whose owner stopped without EndCapture (scene reload).</summary>
	public static void ResetCapture()
	{
		lock (_lock)
		{
			_captureDepth = 0;
		}

		Flush(null);
	}

	/// <summary>Collects the line while a capture scope is open; otherwise prints it immediately.</summary>
	public static void AddOrLog(string section, string line, UE.LogType type = UE.LogType.Log)
	{
		bool capturing;
		lock (_lock)
		{
			capturing = _captureDepth > 0;
		}

		if (capturing)
		{
			Add(section, line, type);
			return;
		}

		Print($"[{section}] {line}", type);
	}

	public static void Add(string section, string line, UE.LogType type = UE.LogType.Log)
	{
		string overflow = null;
		var overflowType = UE.LogType.Log;
		lock (_lock)
		{
			if (!_sections.TryGetValue(section, out var entry))
			{
				entry = new Section();
				_sections.Add(section, entry);
			}

			entry.Text.Append("\n  ").Append(line);
			entry.Count++;
			if (type == UE.LogType.Warning || type == UE.LogType.Error)
			{
				entry.Type = type;
			}

			if (entry.Count >= MaxLinesPerSection)
			{
				overflow = Format(section, entry, null);
				overflowType = entry.Type;
				_sections.Remove(section);
			}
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
			if (_sections.Count == 0)
			{
				return;
			}

			messages = new List<(string, UE.LogType)>(_sections.Count);
			foreach (var item in _sections)
			{
				messages.Add((Format(item.Key, item.Value, scope), item.Value.Type));
			}
			_sections.Clear();
		}

		foreach (var (text, type) in messages)
		{
			Print(text, type);
		}
	}

	private static void Print(string text, UE.LogType type)
	{
		if (type == UE.LogType.Log)
		{
			UE.Debug.Log(text);
		}
		else
		{
			UE.Debug.LogWarning(text);
		}
	}

	private static string Format(string section, Section entry, string scope)
	{
		var header = string.IsNullOrEmpty(scope) ? $"[{section}] {entry.Count}" : $"[{section}] {entry.Count} for '{scope}'";
		return header + ":" + entry.Text;
	}
}

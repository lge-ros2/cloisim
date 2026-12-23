/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace CLOiSim.EditorTools
{
	/// <summary>
	/// Editor-side overrides for CLOiSim environment variables, so they can be
	/// changed without relaunching the editor from a shell.
	///
	/// Overrides are stored per project in EditorPrefs and written into this editor
	/// process's environment on every domain reload. Entering Play Mode reloads the
	/// domain in this project (Enter Play Mode Options are off), so a change made
	/// here takes effect on the next Play. Player builds are unaffected; use
	/// Release/run.sh or run.bat there.
	/// </summary>
	[InitializeOnLoad]
	public static class CLOiSimEnvironmentOverrides
	{
		public readonly struct Variable
		{
			public readonly string Name;
			// Non-null for an on/off variable: checking it sets exactly this value,
			// unchecking removes the override. Null for a free-text variable.
			public readonly string FlagValue;
			public readonly string DefaultHint;
			public readonly string Description;

			public bool IsFlag => FlagValue != null;

			public Variable(string name, string flagValue, string defaultHint, string description)
			{
				Name = name;
				FlagValue = flagValue;
				DefaultHint = defaultHint;
				Description = description;
			}
		}

		// Names come from CLOiSimEnv; keep descriptions in sync with Release/README.md.
		// CLOISIM_FILES/MODEL/WORLD_PATH are left out: the editor ignores them.
		public static readonly Variable[] Variables =
		{
			new(CLOiSimEnv.DeviceHzLog, "1", "off", "Log every device publishHz and [PROF] report (editor only)"),
			new(CLOiSimEnv.ArticulationDebug, "1", "off", "Log every ArticulationBody during import"),
			new(CLOiSimEnv.ServicePort, null, "8080", "WebSocket service port"),
			new(CLOiSimEnv.Quality, null, "3", "Graphics quality preset 0-4"),
			new(CLOiSimEnv.UrtBackend, null, "compute (Linux/Vulkan) / auto", "compute, hardware or auto"),
			new(CLOiSimEnv.PhysXBackendThreads, null, "Unity request", "PhysX workers (0 = simulation thread only)"),
			new(CLOiSimEnv.PhysXAutoIterations, null, "1", "PhysX 5 frequency-based iterations: 1 = on, 0 = off"),
			new(CLOiSimEnv.PhysXCompliantContact, null, "1", "PhysX 5 compliant contact from SDF kp/kd: 1 = on, 0 = off"),
			new(CLOiSimEnv.LoadFrameBudgetMs, null, "33", "Main-thread ms per frame while loading"),
			new(CLOiSimEnv.MeshParseJobs, null, "CPU cores / 2", "Mesh parse worker threads"),
			new(CLOiSimEnv.VhacdJobs, null, "CPU cores / 2 (2-4)", "Concurrent V-HACD decompositions"),
			new(CLOiSimEnv.VhacdResolution, null, "100000", "V-HACD voxel resolution"),
			new(CLOiSimEnv.VhacdMaxHulls, null, "32", "Max convex hulls per mesh"),
			// The cache is on by default, so the useful switch is turning it off (=0).
			new(CLOiSimEnv.VhacdCache, "0", "on", "Check to DISABLE the V-HACD disk cache"),
			new(CLOiSimEnv.VhacdCacheDir, null, "~/.cache/cloisim/vhacd", "V-HACD disk cache directory"),
		};

		// Per project, so several CLOiSim checkouts on one machine do not share overrides.
		private static readonly string PrefsPrefix = $"CLOiSim.Env.{StableHash(Application.dataPath):X8}.";

		static CLOiSimEnvironmentOverrides()
		{
			CaptureLaunchValuesOnce();
			ApplyAll();
		}

		public static bool IsOverridden(in string name) => EditorPrefs.GetBool(PrefsPrefix + name + ".enabled", false);

		public static string GetOverrideValue(in string name) => EditorPrefs.GetString(PrefsPrefix + name + ".value", string.Empty);

		public static void SetOverride(in string name, bool enabled, in string value)
		{
			EditorPrefs.SetBool(PrefsPrefix + name + ".enabled", enabled);
			EditorPrefs.SetString(PrefsPrefix + name + ".value", value ?? string.Empty);
			Apply(name);
		}

		/// <summary>The value the editor process was launched with (null when unset).</summary>
		public static string GetLaunchValue(in string name)
		{
			return SessionState.GetBool(LaunchHasKey(name), false)
				? SessionState.GetString(LaunchValueKey(name), string.Empty)
				: null;
		}

		public static void ApplyAll()
		{
			foreach (var variable in Variables)
			{
				Apply(variable);
			}
		}

		private static void Apply(in string name)
		{
			foreach (var variable in Variables)
			{
				if (variable.Name == name)
				{
					Apply(variable);
					return;
				}
			}
		}

		private static void Apply(in Variable variable)
		{
			var name = variable.Name;
			var value = !IsOverridden(name)
				? GetLaunchValue(name)
				: (variable.FlagValue ?? GetOverrideValue(name));
			Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(value) ? null : value);
		}

		// The process environment survives domain reloads, so after an override has
		// been applied it no longer shows the launch value. Record that value once per
		// editor session (SessionState is cleared when the editor quits) so turning an
		// override off restores it.
		private static void CaptureLaunchValuesOnce()
		{
			foreach (var variable in Variables)
			{
				// Existing entries can predate a newly added variable in the same editor session.
				var key = LaunchHasKey(variable.Name);
				if (SessionState.GetBool(key, false) == SessionState.GetBool(key, true))
					continue;

				var value = Environment.GetEnvironmentVariable(variable.Name);
				SessionState.SetBool(key, value != null);
				SessionState.SetString(LaunchValueKey(variable.Name), value ?? string.Empty);
			}
		}

		// string.GetHashCode() is not guaranteed stable across processes (randomized on
		// CoreCLR), which would lose the stored overrides on every editor restart.
		private static uint StableHash(in string text)
		{
			var hash = 2166136261u; // FNV-1a
			foreach (var c in text)
			{
				hash = (hash ^ c) * 16777619u;
			}
			return hash;
		}

		private static string LaunchHasKey(in string name) => "CLOiSim.Env.Launch.Has." + name;

		private static string LaunchValueKey(in string name) => "CLOiSim.Env.Launch.Value." + name;
	}

	public class CLOiSimEnvironmentWindow : EditorWindow
	{
		private Vector2 _scroll;

		[MenuItem("CLOiSim/Environment Variables...")]
		private static void Open()
		{
			var window = GetWindow<CLOiSimEnvironmentWindow>("CLOiSim Environment");
			window.minSize = new Vector2(560, 360);
		}

		private void OnGUI()
		{
			EditorGUILayout.HelpBox(
				"Overrides are applied to this editor process and take effect on the next Play. " +
				"They are kept per project across editor restarts and do not affect player builds " +
				"(use Release/run.sh or run.bat there).",
				MessageType.Info);

			if (EditorApplication.isPlaying)
			{
				EditorGUILayout.HelpBox("Play Mode is running: changes apply after you stop and press Play again.", MessageType.Warning);
			}

			EditorGUILayout.Space();

			_scroll = EditorGUILayout.BeginScrollView(_scroll);
			foreach (var variable in CLOiSimEnvironmentOverrides.Variables)
			{
				DrawVariable(variable);
			}
			EditorGUILayout.EndScrollView();

			EditorGUILayout.Space();
			using (new EditorGUILayout.HorizontalScope())
			{
				GUILayout.FlexibleSpace();
				if (GUILayout.Button("Clear All Overrides", GUILayout.Width(160)))
				{
					foreach (var variable in CLOiSimEnvironmentOverrides.Variables)
					{
						CLOiSimEnvironmentOverrides.SetOverride(variable.Name, false, CLOiSimEnvironmentOverrides.GetOverrideValue(variable.Name));
					}
				}
			}
		}

		private static void DrawVariable(in CLOiSimEnvironmentOverrides.Variable variable)
		{
			var name = variable.Name;
			var overridden = CLOiSimEnvironmentOverrides.IsOverridden(name);
			var value = CLOiSimEnvironmentOverrides.GetOverrideValue(name);

			using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
			{
				using (new EditorGUILayout.HorizontalScope())
				{
					EditorGUI.BeginChangeCheck();
					var newOverridden = EditorGUILayout.ToggleLeft(
						new GUIContent(name, variable.Description), overridden, EditorStyles.boldLabel, GUILayout.Width(280));

					// An on/off variable is a single checkbox: checked means "set to FlagValue".
					var newValue = variable.FlagValue ?? value;
					if (!variable.IsFlag)
					{
						using (new EditorGUI.DisabledScope(!newOverridden))
						{
							newValue = EditorGUILayout.TextField(value);
						}
					}

					if (EditorGUI.EndChangeCheck())
					{
						CLOiSimEnvironmentOverrides.SetOverride(name, newOverridden, newValue);
					}
				}

				var launchValue = CLOiSimEnvironmentOverrides.GetLaunchValue(name);
				var launchText = launchValue == null ? "unset" : $"'{launchValue}'";
				EditorGUILayout.LabelField(
					$"{variable.Description}  |  default: {variable.DefaultHint}  |  at editor launch: {launchText}",
					EditorStyles.miniLabel);
			}
		}
	}
}
#endif

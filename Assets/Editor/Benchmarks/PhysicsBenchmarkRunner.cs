/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CLOiSim.Benchmarks
{
	// Batch mode entry point of the physics benchmark: opens the main scene and enters play mode.
	// The run itself is PhysicsBenchmark (runtime), which reads the -physicsBenchmark/-bench* arguments and exits the editor.
	//   Unity -batchmode -projectPath . -executeMethod CLOiSim.Benchmarks.PhysicsBenchmarkRunner.Run
	//         -world <file.world> -physicsBenchmark <outputDir> [...]
	// See scripts/run-physics-benchmark.sh.
	[InitializeOnLoad]
	public static class PhysicsBenchmarkRunner
	{
		private const string MainScenePath = "Assets/Scenes/MainScene.unity";
		private const string RunningKey = "CLOiSim.PhysicsBenchmark.Running";
		private const int ExitCodePlayModeEnded = 5;

		// Domain reloads drop event handlers, so the guard is re-registered on every load; the flag survives in SessionState.
		static PhysicsBenchmarkRunner()
		{
			EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
		}

		public static void Run()
		{
			Debug.Log("[PhysicsBenchmarkRunner] opening " + MainScenePath + " and entering play mode");
			SessionState.SetBool(RunningKey, true);
			EditorSceneManager.OpenScene(MainScenePath);
			EditorApplication.EnterPlaymode();
		}

		// PhysicsBenchmark exits the editor itself. Back in edit mode means play mode ended before that
		// (e.g. a script reload or a watchdog); exit instead of idling until the caller's timeout.
		private static void OnPlayModeStateChanged(PlayModeStateChange change)
		{
			if (change != PlayModeStateChange.EnteredEditMode || !SessionState.GetBool(RunningKey, false))
			{
				return;
			}
			SessionState.EraseBool(RunningKey);
			if (Application.isBatchMode)
			{
				Debug.LogError("[PhysicsBenchmarkRunner] play mode ended before the benchmark finished");
				EditorApplication.Exit(ExitCodePlayModeEnded);
			}
		}
	}
}

/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections;
using System.Collections.Generic;
using Lge.PhysicsBackend.PhysX5;
using SDFormat;
using SDFormat.Helper;
using UnityEngine;

public sealed class Physx5Plugin : CLOiSimPlugin
{
	protected override void OnAwake()
	{
		_type = ICLOiSimPlugin.Type.NONE;
	}

	protected override IEnumerator OnStart()
	{
		if (!PhysicsBackendInfo.IsActive)
			yield break;

		var model = GetComponent<SDFormat.Helper.Model>();
		if (model == null)
		{
			Debug.LogError("Physx5Plugin requires a model.");
			yield break;
		}

		var plugin = GetPluginParameters();
		var position = ReadIterations(plugin, "solver/position_iterations");
		var velocity = ReadIterations(plugin, "solver/velocity_iterations");
		// A world <include> can be marked nested even when it owns the entire robot.
		var bodies = model.isNested && !model.gameObject.IsRootModel()
			? DetachedIslandUtil.GetComponentsInChildrenIncludingOwnedDetachedIslands<ArticulationBody>(transform)
			: DetachedIslandUtil.GetComponentsInChildrenIncludingDetachedIslands<ArticulationBody>(transform);
		var applied = false;
		foreach (var body in bodies)
		{
			if (!body.enabled || !body.isRoot)
				continue;
			if (position.HasValue)
				body.solverIterations = position.Value;
			if (velocity.HasValue)
				body.solverVelocityIterations = velocity.Value;
			applied = true;
		}
		if (!applied)
			Debug.LogWarning($"Physx5Plugin: no articulation root under {name}.");
	}

	public static void ApplyAutoIterations(GameObject importedRoot, float maxStepSize)
	{
		if (!PhysicsBackendInfo.IsActive || CLOiSimEnv.IsSet(CLOiSimEnv.PhysXAutoIterations, "0"))
			return;

		// Match PxWorld::SimulateSubsteps: equal subdivisions, capped at 64.
		var dt = Time.fixedDeltaTime;
		var steps = maxStepSize > 0f ? Mathf.CeilToInt(Mathf.Min(64f, dt / maxStepSize)) : 1;
		var hz = steps / dt;
		var scale = Mathf.Pow(100f / hz, 0.4f);
		int Scale(int count) => Mathf.Clamp(Mathf.RoundToInt(count * scale), 1, 255);
		var position = Scale(UnityEngine.Physics.defaultSolverIterations);
		var velocity = Scale(UnityEngine.Physics.defaultSolverVelocityIterations);
		Debug.Log($"[PhysX5] auto frequency={hz:F2} Hz iterations={position}/{velocity} before model overrides");
		foreach (var (_, body, _) in SolverRoots(importedRoot))
		{
			body.solverIterations = position;
			body.solverVelocityIterations = velocity;
		}
	}

	internal static void LogSolverIterations(GameObject importedRoot)
	{
		if (!PhysicsBackendInfo.IsActive)
			return;

		foreach (var (model, body, index) in SolverRoots(importedRoot))
		{
			LoadLog.ForModel(model, "PhysX5 Iterations", $"root[{index}]={body.name} " +
				$"iterations={body.solverIterations}/{body.solverVelocityIterations}");
		}
	}

	private static IEnumerable<(SDFormat.Helper.Model, ArticulationBody, int)> SolverRoots(GameObject importedRoot)
	{
		foreach (var model in importedRoot.GetComponentsInChildren<SDFormat.Helper.Model>())
		{
			if (model.gameObject != importedRoot && !model.gameObject.IsRootModel())
				continue;

			var bodies = DetachedIslandUtil.GetComponentsInChildrenIncludingDetachedIslands<ArticulationBody>(
				model.transform);
			var rootIndex = 0;
			foreach (var body in bodies)
			{
				if (!body.enabled || !body.isRoot)
					continue;

				yield return (model, body, rootIndex++);
			}
		}
	}

	private static int? ReadIterations(Plugin plugin, string path)
	{
		if (!plugin.HasElement(path))
			return null;
		if (int.TryParse(plugin.GetValue<string>(path), out var count) && count >= 1 && count <= 255)
			return count;
		Debug.LogWarning($"Physx5Plugin: {path} must be 1..255; retaining the imported value.");
		return null;
	}
}

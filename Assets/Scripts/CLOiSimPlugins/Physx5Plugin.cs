/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections;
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
		var position = ReadIterations(plugin, "solver/position_iterations", UnityEngine.Physics.defaultSolverIterations);
		var velocity = ReadIterations(plugin, "solver/velocity_iterations", UnityEngine.Physics.defaultSolverVelocityIterations);
		var bodies = model.isNested
			? DetachedIslandUtil.GetComponentsInChildrenIncludingOwnedDetachedIslands<ArticulationBody>(transform)
			: DetachedIslandUtil.GetComponentsInChildrenIncludingDetachedIslands<ArticulationBody>(transform);
		var applied = false;
		foreach (var body in bodies)
		{
			if (!body.enabled || !body.isRoot)
				continue;
			body.solverIterations = position;
			body.solverVelocityIterations = velocity;
			applied = true;
		}
		if (!applied)
			Debug.LogWarning($"Physx5Plugin: no articulation root under {name}.");
	}

	private static int ReadIterations(Plugin plugin, string path, int fallback)
	{
		if (!plugin.HasElement(path))
			return fallback;
		if (int.TryParse(plugin.GetValue<string>(path), out var count) && count >= 1 && count <= 255)
			return count;
		Debug.LogWarning($"Physx5Plugin: {path} must be 1..255; using {fallback}.");
		return fallback;
	}
}

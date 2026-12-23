/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Globalization;
using System.IO;

/// <summary>
/// CLOiSim environment variable names and parsing helpers.
/// Keep the names in sync with Release/README.md "Optional Environment Variables",
/// Release/run.sh and the editor's CLOiSimEnvironmentWindow.
/// </summary>
public static class CLOiSimEnv
{
	public const string FilesPath = "CLOISIM_FILES_PATH";
	public const string ModelPath = "CLOISIM_MODEL_PATH";
	public const string WorldPath = "CLOISIM_WORLD_PATH";
	public const string ServicePort = "CLOISIM_SERVICE_PORT";
	public const string Quality = "CLOISIM_QUALITY";
	public const string UrtBackend = "CLOISIM_URT_BACKEND";
	public const string PhysXBackendThreads = "PHYSX_BACKEND_THREADS";
	public const string PhysXAutoIterations = "CLOISIM_PHYSX_AUTO_ITERATIONS";
	public const string PhysXCompliantContact = "CLOISIM_PHYSX_COMPLIANT_CONTACT";
	public const string LoadFrameBudgetMs = "CLOISIM_LOAD_FRAME_BUDGET_MS";
	public const string MeshParseJobs = "CLOISIM_MESH_PARSE_JOBS";
	public const string VhacdJobs = "CLOISIM_VHACD_JOBS";
	public const string VhacdResolution = "CLOISIM_VHACD_RESOLUTION";
	public const string VhacdMaxHulls = "CLOISIM_VHACD_MAX_HULLS";
	public const string VhacdCache = "CLOISIM_VHACD_CACHE";
	public const string VhacdCacheDir = "CLOISIM_VHACD_CACHE_DIR";
	public const string DeviceHzLog = "CLOISIM_DEVICE_HZ_LOG";
	public const string ArticulationDebug = "CLOISIM_AB_DEBUG";

	/// <summary>The variable's value, or null when it is unset or empty.</summary>
	public static string Get(string name)
	{
		var value = Environment.GetEnvironmentVariable(name);
		return string.IsNullOrEmpty(value) ? null : value;
	}

	/// <summary>True when the variable is set to exactly <paramref name="flagValue"/>.</summary>
	public static bool IsSet(string name, string flagValue = "1")
	{
		return Get(name) == flagValue;
	}

	public static bool TryGetInt(string name, out int value)
	{
		value = 0;
		var text = Get(name);
		return text != null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	public static bool TryGetDouble(string name, out double value)
	{
		value = 0;
		var text = Get(name);
		return text != null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
	}

	/// <summary>Splits a separator-delimited path list, or returns null when unset or empty.</summary>
	public static string[] SplitPathList(string value, char separator)
	{
		return string.IsNullOrEmpty(value)
			? null
			: value.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries);
	}

	/// <summary>A platform path-separator-delimited path list, or null when the variable is unset or empty.</summary>
	public static string[] GetPathList(string name)
	{
		return SplitPathList(Get(name), Path.PathSeparator);
	}
}

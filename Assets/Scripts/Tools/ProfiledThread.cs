/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Threading;
using UnityEngine.Profiling;

/// <summary>
/// Wraps a thread body so the thread is registered with the Unity Profiler and
/// shows up in the Timeline under the given group.
/// </summary>
public static class ProfiledThread
{
	public static ThreadStart Wrap(string groupName, string threadName, ThreadStart body)
	{
		return () =>
		{
			Profiler.BeginThreadProfiling(groupName, threadName);
			try
			{
				body();
			}
			finally
			{
				Profiler.EndThreadProfiling();
			}
		};
	}

	public static ParameterizedThreadStart Wrap(string groupName, string threadName, ParameterizedThreadStart body)
	{
		return param =>
		{
			Profiler.BeginThreadProfiling(groupName, threadName);
			try
			{
				body(param);
			}
			finally
			{
				Profiler.EndThreadProfiling();
			}
		};
	}
}

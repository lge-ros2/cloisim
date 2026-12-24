/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lge.Vhacd;
using UnityEngine;

public static class VHACD
{
	private static readonly int NumOfLimitConvexMeshTriangles = 255;
	private static readonly float DegenerateThreshold = 1e-4f;

	// Cache decomposition results keyed by source Mesh.
	// Many models share identical meshes (wheels, bolts, repeated parts) — caching avoids
	// recomputing the same convex decomposition multiple times.
	private static readonly Dictionary<Mesh, List<Mesh>> _resultCache = new();
	private static int _cacheGeneration;

	// In-flight decomposition tasks keyed by source Mesh (main-thread access only).
	// Concurrent ApplyAsync() calls that need the same Mesh join the same task.
	private static readonly Dictionary<Mesh, Task<HullData[]>> _inFlight = new();

	// Limits the number of concurrent native decompositions. V-HACD itself is multi-threaded
	// (asyncACD), so a small default avoids CPU oversubscription.
	private static readonly int MaxConcurrentJobs = ReadEnvInt(CLOiSimEnv.VhacdJobs, Mathf.Clamp(Environment.ProcessorCount / 2, 2, 4), 1);
	private static readonly SemaphoreSlim _gate = new(MaxConcurrentJobs, MaxConcurrentJobs);

	private static readonly HullData[] EmptyHulls = new HullData[0];

	// Disk cache (lazily created on the main thread, null when disabled or unavailable).
	private static VhacdCache _diskCache = null;
	private static bool _diskCacheInitialized = false;

	public static VhacdParameters Params = CreateDefaultParams();

	private static VhacdParameters CreateDefaultParams()
	{
		var parameters = VhacdParameters.Default;
		parameters.Resolution = (uint)ReadEnvInt(CLOiSimEnv.VhacdResolution, (int)parameters.Resolution, 1);
		parameters.MaxConvexHulls = (uint)ReadEnvInt(CLOiSimEnv.VhacdMaxHulls, (int)parameters.MaxConvexHulls, 1);
		return parameters;
	}

	private static int ReadEnvInt(string name, int defaultValue, int minValue)
	{
		return CLOiSimEnv.TryGetInt(name, out var value) ? Mathf.Max(value, minValue) : defaultValue;
	}

	private static VhacdCache GetDiskCache()
	{
		if (_diskCacheInitialized)
		{
			return _diskCache;
		}
		_diskCacheInitialized = true;

		try
		{
			if (CLOiSimEnv.IsSet(CLOiSimEnv.VhacdCache, "0"))
			{
				return null;
			}

			var directory = CLOiSimEnv.Get(CLOiSimEnv.VhacdCacheDir);
			if (string.IsNullOrEmpty(directory))
			{
				if (Application.platform == RuntimePlatform.WindowsPlayer ||
					Application.platform == RuntimePlatform.WindowsEditor)
				{
					var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
					directory = Path.Combine(localAppData, "cloisim", "vhacd");
				}
				else
				{
					var cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
					if (string.IsNullOrEmpty(cacheHome))
					{
						cacheHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
					}
					directory = Path.Combine(cacheHome, "cloisim", "vhacd");
				}
			}

			if (directory == "~" || directory.StartsWith("~/") || directory.StartsWith("~\\"))
			{
				directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), directory.Substring(1).TrimStart('/', '\\'));
			}

			_diskCache = new VhacdCache(directory);
			_diskCache.TrimInBackground();
		}
		catch (Exception e)
		{
			Debug.LogWarning($"[VHACD] Disk cache disabled: {e.Message}");
			_diskCache = null;
		}
		return _diskCache;
	}

	/// <summary>Replaces the disk cache; null disables it. Intended for tests.</summary>
	public static void SetDiskCache(VhacdCache cache)
	{
		_diskCache = cache;
		_diskCacheInitialized = true;
	}

	/// <summary>Drops a cache set by SetDiskCache(); the default one is created again on next use.</summary>
	public static void ResetDiskCache()
	{
		_diskCache = null;
		_diskCacheInitialized = false;
	}

	public static void ClearCache()
	{
		_cacheGeneration++;
		_resultCache.Clear();
		_inFlight.Clear();
		_convexMeshes.Clear();
	}

	// Cached hull meshes can be destroyed behind the cache (e.g. Resources.UnloadUnusedAssets); evict dead entries.
	private static bool TryGetValidCachedHulls(Mesh mesh, out List<Mesh> hulls)
	{
		if (mesh == null || !_resultCache.TryGetValue(mesh, out hulls))
		{
			hulls = null;
			return false;
		}

		if (hulls == null || hulls.Count == 0)
		{
			_resultCache.Remove(mesh);
			hulls = null;
			return false;
		}

		for (var i = 0; i < hulls.Count; i++)
		{
			if (hulls[i] == null)
			{
				_resultCache.Remove(mesh);
				hulls = null;
				return false;
			}
		}

		return true;
	}

	// Meshes already checked for convexity (main thread only).
	private static readonly Dictionary<Mesh, bool> _convexMeshes = new();

	// A mesh whose volume is within this fraction of its convex hull's volume is used as its own single hull.
	// Authored collision meshes are often already convex (ratio 0.999-1.001); real concavities are far below.
	private const double ConvexVolumeTolerance = 0.01;

	private static bool IsConvex(Vector3[] verts, int[] tris)
	{
		return Vhacd.TryGetConvexity(verts, tris, out var ratio) && Math.Abs(1.0 - ratio) <= ConvexVolumeTolerance;
	}

	private static MeshCollider AddMeshCollider(this GameObject targetObject, Mesh mesh, bool convex = false)
	{
		var meshCollider = targetObject.AddComponent<MeshCollider>();
		meshCollider.sharedMesh = mesh;
		meshCollider.convex = convex;
		meshCollider.cookingOptions = SDFormat.Implement.Collision.CookingOptions;
		meshCollider.hideFlags |= HideFlags.NotEditable;
		return meshCollider;
	}

	// Runs on a background thread: only arrays and Lge.Vhacd are touched here.
	private static Task<HullData[]> StartDecompose(Vector3[] verts, int[] tris, VhacdParameters parameters, VhacdCache cache, string meshName)
	{
		return Task.Run(async () =>
		{
			try
			{
				string key = null;
				if (cache != null)
				{
					key = VhacdCache.ComputeKey(verts, tris, parameters);
					if (cache.TryLoad(key, out var cachedHulls) && cachedHulls != null && cachedHulls.Length > 0)
					{
						return cachedHulls;
					}
				}

				await _gate.WaitAsync().ConfigureAwait(false);
				HullData[] hulls;
				try
				{
					hulls = Vhacd.Decompose(verts, tris, parameters);
				}
				finally
				{
					_gate.Release();
				}

				if (hulls == null || hulls.Length == 0)
				{
					return EmptyHulls;
				}


				if (cache != null)
				{
					cache.Store(key, hulls);
				}
				return hulls;
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[VHACD] Decomposition failed for '{meshName}': {e.Message}");
				return EmptyHulls;
			}
		});
	}

	private sealed class Entry
	{
		public MeshFilter MeshFilter;
		public Mesh Mesh;
		public bool Decompose;
		public bool Convex;
		public Task<HullData[]> Task;
		public bool OwnsInFlight;
	}

	public static IEnumerator ApplyAsync(MeshFilter[] meshFilters)
	{
		if (meshFilters == null || meshFilters.Length == 0)
		{
			yield break;
		}

		var generation = _cacheGeneration;
		var entries = new List<Entry>(meshFilters.Length);

		try
		{
			// Pass 1 (main thread): classify and start background decompositions.
			foreach (var meshFilter in meshFilters)
			{
				if (meshFilter == null || meshFilter.sharedMesh == null)
				{
					var filterName = meshFilter != null ? meshFilter.name : "null";
					Debug.LogWarning($"Skip VHACD({filterName}): missing MeshFilter or sharedMesh");
					continue;
				}

				var mesh = meshFilter.sharedMesh;
				var entry = new Entry() { MeshFilter = meshFilter, Mesh = mesh };
				entries.Add(entry);

				// Skip degenerate/planar meshes that would crash VHACD voxelization
				var size = mesh.bounds.size;
				if (size.x < DegenerateThreshold || size.y < DegenerateThreshold || size.z < DegenerateThreshold)
				{
					Debug.LogWarning($"Skip VHACD({meshFilter.name}): degenerate bounds {size}, using simple MeshCollider");
					continue;
				}

				if (mesh.vertexCount < NumOfLimitConvexMeshTriangles)
				{
					continue;
				}

#if UNITY_EDITOR
#if ENABLE_MERGE_COLLIDER
				LoadLog.ForModel(meshFilter, "Apply VHACD", $"{meshFilter.gameObject.name}::{meshFilter.name}::{mesh.name} -> {mesh.vertexCount}, EnableMergeCollider will be ignored.");
#else
				LoadLog.ForModel(meshFilter, "Apply VHACD", $"{meshFilter.gameObject.name}::{meshFilter.name}::{mesh.name} -> {mesh.vertexCount}");
#endif
#endif
				if (TryGetValidCachedHulls(mesh, out _))
				{
					entry.Decompose = true;
				}
				else if (_inFlight.TryGetValue(mesh, out var running))
				{
					entry.Decompose = true;
					entry.Task = running;
				}
				else if (_convexMeshes.TryGetValue(mesh, out var knownConvex) && knownConvex)
				{
					// Already convex: the mesh itself is its single hull, no decomposition needed.
					entry.Convex = true;
				}
				else
				{
					// Mesh access is main-thread only, so read the arrays here.
					var verts = mesh.vertices;
					var tris = mesh.triangles;

					if (!_convexMeshes.TryGetValue(mesh, out var isConvex))
					{
						isConvex = IsConvex(verts, tris);
						_convexMeshes[mesh] = isConvex;
					}

					if (isConvex)
					{
						entry.Convex = true;
					}
					else
					{
						entry.Decompose = true;
						entry.Task = StartDecompose(verts, tris, Params, GetDiskCache(), mesh.name);
						entry.OwnsInFlight = true;
						_inFlight[mesh] = entry.Task;
					}
				}
			}

			// Pass 2: wait for all background work, blocking within the frame budget before giving a frame back.
			foreach (var entry in entries)
			{
				if (entry.Task == null)
				{
					continue;
				}

				while (!LoadFrameBudget.TryWait(entry.Task, "vhacd"))
				{
					yield return null;
				}
			}

			// Pass 3 (main thread): build hull meshes and add colliders in the original order.
			foreach (var entry in entries)
			{
				var meshFilter = entry.MeshFilter;
				var mesh = entry.Mesh;

				if (meshFilter == null || meshFilter.gameObject == null || mesh == null)
				{
					continue;
				}
				if (meshFilter.sharedMesh != mesh)
				{
					Debug.LogWarning($"Skip VHACD({meshFilter.name}): sharedMesh changed during decomposition");
					continue;
				}

				if (!entry.Decompose)
				{
					meshFilter.gameObject.AddMeshCollider(mesh, entry.Convex);
					continue;
				}

				// A pre-clear job may finish its own colliders, but must not read or publish newer cache entries.
				var currentGeneration = generation == _cacheGeneration;
				if (!currentGeneration || !TryGetValidCachedHulls(mesh, out var colliderMeshes))
				{
					if (entry.Task == null)
					{
						Debug.LogWarning($"VHACD({meshFilter.name}): cached hulls were invalidated during load, using simple MeshCollider");
						meshFilter.gameObject.AddMeshCollider(mesh);
						continue;
					}

					var hullDataList = entry.Task.IsFaulted ? EmptyHulls : entry.Task.Result;

					// Consumed: no longer in flight.
					if (_inFlight.TryGetValue(mesh, out var registered) && ReferenceEquals(registered, entry.Task))
					{
						_inFlight.Remove(mesh);
					}

					if (hullDataList.Length == 0)
					{
						Debug.LogWarning($"VHACD({meshFilter.name}): decomposition produced no hulls, using simple MeshCollider");
						meshFilter.gameObject.AddMeshCollider(mesh);
						continue;
					}

					colliderMeshes = new List<Mesh>(hullDataList.Length);
					foreach (var hullData in hullDataList)
					{
						// V-HACD can emit flat zero-volume hulls; they fail convex cooking and add nothing.
						if (hullData.Volume <= 0 || hullData.Vertices.Length < 4)
						{
							continue;
						}

						var hullMesh = new Mesh();
						hullMesh.SetVertices(hullData.Vertices);
						hullMesh.SetTriangles(hullData.Triangles, 0);
						colliderMeshes.Add(hullMesh);
					}
					if (colliderMeshes.Count == 0)
					{
						Debug.LogWarning($"VHACD({meshFilter.name}): only degenerate hulls produced, using simple MeshCollider");
						meshFilter.gameObject.AddMeshCollider(mesh);
						continue;
					}
					if (currentGeneration)
						_resultCache[mesh] = colliderMeshes;
				}

				for (var index = 0; index < colliderMeshes.Count; index++)
				{
					var colliderMesh = colliderMeshes[index];
					colliderMesh.name = "VHACD_" + meshFilter.name + "_" + index;
					meshFilter.gameObject.AddMeshCollider(colliderMesh, true);
				}
			}
		}
		finally
		{
			foreach (var entry in entries)
			{
				if (entry.OwnsInFlight &&
					!ReferenceEquals(entry.Mesh, null) &&
					_inFlight.TryGetValue(entry.Mesh, out var registered) &&
					ReferenceEquals(registered, entry.Task))
				{
					_inFlight.Remove(entry.Mesh);
				}
			}
		}
	}
}

/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Lge.Vhacd;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UE = UnityEngine;

namespace CLOiSim.Tests.EditMode
{
	[TestFixture]
	public class LoadLogTests
	{
		[SetUp]
		public void SetUp()
		{
			LoadLog.ResetCapture();
		}

		[TearDown]
		public void TearDown()
		{
			LoadLog.ResetCapture();
		}

		[Test]
		public void ForModel_GroupsByRootAndCategoryAndCountsDuplicates()
		{
			var first = new GameObject("robot_0");
			var second = new GameObject("robot_1");
			try
			{
				first.AddComponent<SDFormat.Helper.Model>();
				second.AddComponent<SDFormat.Helper.Model>();
				var nested = new GameObject("hand");
				nested.transform.SetParent(first.transform);
				nested.AddComponent<SDFormat.Helper.Model>();
				LoadLog.BeginCapture();
				for (var i = 0; i < 201; i++)
					LoadLog.ForModel(nested.transform, "Mesh", "cylinder");
				LoadLog.ForModel(first.transform, "Mesh", "box", LogType.Warning);
				LoadLog.ForModel(second.transform, "Mesh", "cylinder");
				LoadLog.ForModel(first.transform, "Contact", "wheel");
				LogAssert.Expect(LogType.Warning, "[Mesh] [model=robot_0] 202 for 'world':\n  cylinder (x201)\n  box");
				LogAssert.Expect(LogType.Log, "[Mesh] [model=robot_1] 1 for 'world':\n  cylinder");
				LogAssert.Expect(LogType.Log, "[Contact] [model=robot_0] 1 for 'world':\n  wheel");
				LoadLog.EndCapture("world");
				LogAssert.Expect(LogType.Log, "[Mesh] [model=robot_0] outside");
				LoadLog.ForModel(first.transform, "Mesh", "outside");
			}
			finally
			{
				UE.Object.DestroyImmediate(first);
				UE.Object.DestroyImmediate(second);
			}
		}

		[Test]
		public void Flush_ErrorLine_PrintsViaDebugLogError()
		{
			LoadLog.Add("ErrSec", "boom", LogType.Error);

			LogAssert.Expect(LogType.Error, new Regex(@"\[ErrSec\] 1 for 'scopeA':\n  boom"));
			LoadLog.Flush("scopeA");
		}

		[Test]
		public void Flush_WarningLine_PrintsViaDebugLogWarning()
		{
			LoadLog.Add("WarnSec", "caution", LogType.Warning);

			LogAssert.Expect(LogType.Warning, new Regex(@"\[WarnSec\] 1:\n  caution"));
			LoadLog.Flush(null);
		}

		[Test]
		public void Add_ErrorFollowedByWarning_PreservesErrorSeverity()
		{
			LoadLog.Add("NoDowngrade", "fatal failure", LogType.Error);
			LoadLog.Add("NoDowngrade", "minor warning", LogType.Warning);
			LoadLog.Add("NoDowngrade", "info note", LogType.Log);

			LogAssert.Expect(LogType.Error, new Regex(@"\[NoDowngrade\] 3:\n  fatal failure\n  minor warning\n  info note"));
			LoadLog.Flush(null);
		}

		[Test]
		public void Add_WarningFollowedByError_EscalatesToErrorSeverity()
		{
			LoadLog.Add("Escalate", "minor warning", LogType.Warning);
			LoadLog.Add("Escalate", "fatal failure", LogType.Error);

			LogAssert.Expect(LogType.Error, new Regex(@"\[Escalate\] 2:\n  minor warning\n  fatal failure"));
			LoadLog.Flush(null);
		}

		[Test]
		public void BeginEndCapture_NestedScopes_OnlyFlushesWhenDepthReturnsToZero()
		{
			var received = new List<(string message, LogType type)>();
			Application.LogCallback handler = (condition, _, type) =>
			{
				if (condition.Contains("[NestedSec]"))
				{
					received.Add((condition, type));
				}
			};

			Application.logMessageReceived += handler;
			try
			{
				LoadLog.BeginCapture();
				LoadLog.BeginCapture();
				LoadLog.AddOrLog("NestedSec", "first", LogType.Log);

				LoadLog.EndCapture("inner");
				Assert.AreEqual(0, received.Count, "Inner EndCapture must not flush while outer capture is open.");

				LoadLog.AddOrLog("NestedSec", "second", LogType.Log);
				LoadLog.EndCapture("outer");

				Assert.AreEqual(1, received.Count);
				Assert.AreEqual(LogType.Log, received[0].type);
				StringAssert.Contains("[NestedSec] 2 for 'outer':", received[0].message);
				StringAssert.Contains("first", received[0].message);
				StringAssert.Contains("second", received[0].message);
			}
			finally
			{
				Application.logMessageReceived -= handler;
			}
		}

		[Test]
		public void ResetCapture_FlushesOpenScopesAndResetsDepth()
		{
			var received = new List<(string message, LogType type)>();
			Application.LogCallback handler = (condition, _, type) =>
			{
				if (condition.Contains("[ResetSec]"))
				{
					received.Add((condition, type));
				}
			};

			Application.logMessageReceived += handler;
			try
			{
				LoadLog.BeginCapture();
				LoadLog.BeginCapture();
				LoadLog.AddOrLog("ResetSec", "buffered", LogType.Log);
				Assert.AreEqual(0, received.Count);

				LoadLog.ResetCapture();
				Assert.AreEqual(1, received.Count);
				StringAssert.Contains("[ResetSec] 1:", received[0].message);
				StringAssert.Contains("buffered", received[0].message);

				LoadLog.AddOrLog("ResetSec", "immediate", LogType.Log);
				Assert.AreEqual(2, received.Count, "After ResetCapture, AddOrLog must print immediately.");
				Assert.AreEqual("[ResetSec] immediate", received[1].message);
			}
			finally
			{
				Application.logMessageReceived -= handler;
			}
		}

		[Test]
		public void AddOrLog_PrintsImmediatelyOutsideCaptureAndBuffersInsideCapture()
		{
			var received = new List<(string message, LogType type)>();
			Application.LogCallback handler = (condition, _, type) =>
			{
				if (condition.Contains("[OrLogSec]"))
				{
					received.Add((condition, type));
				}
			};

			Application.logMessageReceived += handler;
			try
			{
				LoadLog.AddOrLog("OrLogSec", "direct", LogType.Warning);
				Assert.AreEqual(1, received.Count);
				Assert.AreEqual(LogType.Warning, received[0].type);
				Assert.AreEqual("[OrLogSec] direct", received[0].message);

				LoadLog.BeginCapture();
				LoadLog.AddOrLog("OrLogSec", "captured", LogType.Warning);
				Assert.AreEqual(1, received.Count);

				LoadLog.EndCapture("done");
				Assert.AreEqual(2, received.Count);
				Assert.AreEqual(LogType.Warning, received[1].type);
				StringAssert.Contains("[OrLogSec] 1 for 'done':", received[1].message);
				StringAssert.Contains("captured", received[1].message);
			}
			finally
			{
				Application.logMessageReceived -= handler;
			}
		}

		[Test]
		public void Add_ReachesMaxLinesPerSection_FlushesOverflowBatch()
		{
			var received = new List<string>();
			Application.LogCallback handler = (condition, _, _) =>
			{
				if (condition.Contains("[OverflowSec]"))
				{
					received.Add(condition);
				}
			};

			Application.logMessageReceived += handler;
			try
			{
				for (var i = 0; i < 199; i++)
				{
					LoadLog.Add("OverflowSec", $"line-{i}", LogType.Log);
				}
				Assert.AreEqual(0, received.Count, "Should not flush before reaching 200 lines.");

				LoadLog.Add("OverflowSec", "line-199", LogType.Log);
				Assert.AreEqual(1, received.Count, "Should flush automatically at 200 lines.");
				StringAssert.StartsWith("[OverflowSec] 200:", received[0]);

				LoadLog.Add("OverflowSec", "line-200", LogType.Log);
				Assert.AreEqual(1, received.Count);

				LoadLog.Flush("tail");
				Assert.AreEqual(2, received.Count);
				StringAssert.StartsWith("[OverflowSec] 1 for 'tail':", received[1]);
			}
			finally
			{
				Application.logMessageReceived -= handler;
			}
		}

		[Test]
		public void Add_ConcurrentWorkers_LosesZeroLines()
		{
			const int workerCount = 4;
			const int linesPerWorker = 45; // 180 total (< 200 overflow threshold)
			var startGate = new ManualResetEventSlim(false);
			var tasks = new Task[workerCount];

			for (var w = 0; w < workerCount; w++)
			{
				var workerId = w;
				tasks[w] = Task.Run(() =>
				{
					startGate.Wait();
					for (var i = 0; i < linesPerWorker; i++)
					{
						LoadLog.Add("ConcurrentSec", $"w{workerId}-i{i}", LogType.Log);
					}
				});
			}

			startGate.Set();
			Task.WaitAll(tasks);

			string flushed = null;
			Application.LogCallback handler = (condition, _, _) =>
			{
				if (condition.Contains("[ConcurrentSec]"))
				{
					flushed = condition;
				}
			};

			Application.logMessageReceived += handler;
			try
			{
				LoadLog.Flush(null);
			}
			finally
			{
				Application.logMessageReceived -= handler;
			}

			Assert.IsNotNull(flushed);
			StringAssert.StartsWith($"[ConcurrentSec] {workerCount * linesPerWorker}:", flushed);

			var lines = flushed.Split('\n');
			Assert.AreEqual(workerCount * linesPerWorker + 1, lines.Length);

			var seen = new HashSet<string>();
			for (var idx = 1; idx < lines.Length; idx++)
			{
				seen.Add(lines[idx].Trim());
			}

			for (var w = 0; w < workerCount; w++)
			{
				for (var i = 0; i < linesPerWorker; i++)
				{
					Assert.IsTrue(seen.Contains($"w{w}-i{i}"), $"Missing concurrent log line w{w}-i{i}");
				}
			}
		}
	}

	[TestFixture]
	public class LoadFrameBudgetTests
	{
		private string _savedBudgetEnv;

		[SetUp]
		public void SetUp()
		{
			_savedBudgetEnv = Environment.GetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs);
			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, null);
			LoadFrameBudget.ResetClockForTesting();
			LoadFrameBudget.TakeDiagReport();
		}

		[TearDown]
		public void TearDown()
		{
			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, _savedBudgetEnv);
			LoadFrameBudget.ResetClockForTesting();
			LoadFrameBudget.TakeDiagReport();
		}

		[Test]
		public void ElapsedInFrameMs_AdvancesWithinFrameAndResetsOnFrameChange_PauseResilient()
		{
			var frame = 10;
			long ticks = 1000;
			LoadFrameBudget.SetClockForTesting(() => frame, () => ticks, 1.0);

			Assert.AreEqual(0.0, LoadFrameBudget.ElapsedInFrameMs, 1e-6);
			Assert.IsFalse(LoadFrameBudget.ShouldYield);

			ticks = 1015;
			Assert.AreEqual(15.0, LoadFrameBudget.ElapsedInFrameMs, 1e-6);
			Assert.AreEqual(18.0, LoadFrameBudget.RemainingMs, 1e-6);
			Assert.IsFalse(LoadFrameBudget.ShouldYield);

			ticks = 1040;
			Assert.AreEqual(40.0, LoadFrameBudget.ElapsedInFrameMs, 1e-6);
			Assert.IsTrue(LoadFrameBudget.ShouldYield);

			// Simulate a long Editor pause (120 seconds) before advancing to the next frame.
			ticks = 121040;
			frame = 11;
			Assert.AreEqual(0.0, LoadFrameBudget.ElapsedInFrameMs, 1e-6);
			Assert.IsFalse(LoadFrameBudget.ShouldYield);

			ticks = 121052;
			Assert.AreEqual(12.0, LoadFrameBudget.ElapsedInFrameMs, 1e-6);
			Assert.AreEqual(21.0, LoadFrameBudget.RemainingMs, 1e-6);
			Assert.IsFalse(LoadFrameBudget.ShouldYield);
		}

		[Test]
		public void TryWait_CompletedTask_ReturnsTrueImmediatelyWithoutYielding()
		{
			var frame = 5;
			long ticks = 0;
			LoadFrameBudget.SetClockForTesting(() => frame, () => ticks, 1.0);

			// Exhaust frame budget first.
			_ = LoadFrameBudget.ElapsedInFrameMs;
			ticks = 100;
			Assert.IsTrue(LoadFrameBudget.ShouldYield);

			var result = LoadFrameBudget.TryWait(Task.CompletedTask, "doneTask");
			Assert.IsTrue(result);

			var report = LoadFrameBudget.TakeDiagReport();
			StringAssert.DoesNotContain("doneTask.yieldFrames", report);
		}

		[Test]
		public void TryWait_PendingTaskWhenBudgetExhausted_ReturnsFalseAndRecordsYield()
		{
			var frame = 7;
			long ticks = 0;
			LoadFrameBudget.SetClockForTesting(() => frame, () => ticks, 1.0);

			_ = LoadFrameBudget.ElapsedInFrameMs;
			ticks = 50;
			Assert.IsTrue(LoadFrameBudget.ShouldYield);

			var tcs = new TaskCompletionSource<bool>();
			var result = LoadFrameBudget.TryWait(tcs.Task, "slowTask");
			Assert.IsFalse(result);

			var report = LoadFrameBudget.TakeDiagReport();
			StringAssert.Contains("slowTask.yieldFrames=1", report);
		}

		[Test]
		public void BudgetMs_RespectsEnvOverrideAndFallsBackOnInvalidValues()
		{
			Assert.AreEqual(33.0, LoadFrameBudget.BudgetMs, 1e-6);

			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, "50");
			Assert.AreEqual(50.0, LoadFrameBudget.BudgetMs, 1e-6);

			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, "0");
			Assert.AreEqual(33.0, LoadFrameBudget.BudgetMs, 1e-6);

			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, "-12.5");
			Assert.AreEqual(33.0, LoadFrameBudget.BudgetMs, 1e-6);

			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, "invalid");
			Assert.AreEqual(33.0, LoadFrameBudget.BudgetMs, 1e-6);

			Environment.SetEnvironmentVariable(CLOiSimEnv.LoadFrameBudgetMs, null);
			Assert.AreEqual(33.0, LoadFrameBudget.BudgetMs, 1e-6);
		}

		[Test]
		public void TakeDiagReport_ReturnsAccumulatedDiagnosticsAndClears()
		{
			LoadFrameBudget.AddDiag("meshParse.yieldFrames", 2);
			LoadFrameBudget.AddDiag("meshParse.yieldFrames", 3);
			LoadFrameBudget.AddDiag("vhacd.blockedMs", 12);

			var first = LoadFrameBudget.TakeDiagReport();
			StringAssert.Contains("meshParse.yieldFrames=5", first);
			StringAssert.Contains("vhacd.blockedMs=12", first);

			var second = LoadFrameBudget.TakeDiagReport();
			Assert.AreEqual(string.Empty, second);
		}
	}

	[TestFixture]
	public class VHACDResilienceTests
	{
		private static readonly FieldInfo ResultCacheField =
			typeof(VHACD).GetField("_resultCache", BindingFlags.Static | BindingFlags.NonPublic);
		private static readonly FieldInfo InFlightField =
			typeof(VHACD).GetField("_inFlight", BindingFlags.Static | BindingFlags.NonPublic);
		private static readonly FieldInfo ConvexMeshesField =
			typeof(VHACD).GetField("_convexMeshes", BindingFlags.Static | BindingFlags.NonPublic);

		private readonly List<UE.Object> _createdObjects = new();
		private VhacdParameters _savedParams;

		[SetUp]
		public void SetUp()
		{
			_savedParams = VHACD.Params;
			var fastParams = VHACD.Params;
			fastParams.Resolution = 10000;
			fastParams.MaxConvexHulls = 4;
			VHACD.Params = fastParams;

			VHACD.SetDiskCache(null);
			VHACD.ClearCache();
			LoadFrameBudget.ResetClockForTesting();
		}

		[TearDown]
		public void TearDown()
		{
			LoadFrameBudget.ResetClockForTesting();
			VHACD.ClearCache();
			VHACD.ResetDiskCache();
			VHACD.Params = _savedParams;

			for (var i = _createdObjects.Count - 1; i >= 0; i--)
			{
				if (_createdObjects[i] != null)
				{
					UE.Object.DestroyImmediate(_createdObjects[i]);
				}
			}
			_createdObjects.Clear();
		}

		private T Track<T>(T obj) where T : UE.Object
		{
			_createdObjects.Add(obj);
			return obj;
		}

		private static void DrainEnumerator(IEnumerator enumerator, int maxSteps = 20000)
		{
			var steps = 0;
			while (enumerator.MoveNext())
			{
				steps++;
				Assert.Less(steps, maxSteps, "VHACD.ApplyAsync did not finish within step limit.");
				Thread.Sleep(5);
			}
		}

		// Builds two disjoint subdivided watertight cubes (300 verts >= 255, bounds (1,1,1), clearly concave).
		private Mesh CreateConcaveTestMesh(string name = "ConcaveTwoCubes")
		{
			var vertices = new List<Vector3>(300);
			var triangles = new List<int>(1152);

			AppendSubdividedBox(vertices, triangles, new Vector3(0f, 0f, 0f), new Vector3(0.4f, 0.4f, 0.4f), 4);
			AppendSubdividedBox(vertices, triangles, new Vector3(0.6f, 0.6f, 0.6f), new Vector3(1.0f, 1.0f, 1.0f), 4);

			var mesh = Track(new Mesh { name = name });
			mesh.SetVertices(vertices);
			mesh.SetTriangles(triangles, 0);
			mesh.RecalculateNormals();
			mesh.RecalculateBounds();
			return mesh;
		}

		private static void AppendSubdividedBox(
			List<Vector3> vertices, List<int> triangles, Vector3 min, Vector3 max, int subdivisions)
		{
			var dx = max.x - min.x;
			var dy = max.y - min.y;
			var dz = max.z - min.z;

			// Six faces oriented so Cross(uAxis, vAxis) points outward.
			AppendFace(vertices, triangles, new Vector3(min.x, min.y, max.z), new Vector3(dx, 0f, 0f), new Vector3(0f, dy, 0f), subdivisions);
			AppendFace(vertices, triangles, new Vector3(max.x, min.y, min.z), new Vector3(-dx, 0f, 0f), new Vector3(0f, dy, 0f), subdivisions);
			AppendFace(vertices, triangles, new Vector3(max.x, min.y, max.z), new Vector3(0f, 0f, -dz), new Vector3(0f, dy, 0f), subdivisions);
			AppendFace(vertices, triangles, new Vector3(min.x, min.y, min.z), new Vector3(0f, 0f, dz), new Vector3(0f, dy, 0f), subdivisions);
			AppendFace(vertices, triangles, new Vector3(min.x, max.y, max.z), new Vector3(dx, 0f, 0f), new Vector3(0f, 0f, -dz), subdivisions);
			AppendFace(vertices, triangles, new Vector3(min.x, min.y, min.z), new Vector3(dx, 0f, 0f), new Vector3(0f, 0f, dz), subdivisions);
		}

		private static void AppendFace(
			List<Vector3> vertices, List<int> triangles,
			Vector3 origin, Vector3 uAxis, Vector3 vAxis, int subdivisions)
		{
			var baseIndex = vertices.Count;
			var stride = subdivisions + 1;

			for (var v = 0; v <= subdivisions; v++)
			{
				var tv = (float)v / subdivisions;
				for (var u = 0; u <= subdivisions; u++)
				{
					var tu = (float)u / subdivisions;
					vertices.Add(origin + uAxis * tu + vAxis * tv);
				}
			}

			for (var v = 0; v < subdivisions; v++)
			{
				for (var u = 0; u < subdivisions; u++)
				{
					var i00 = baseIndex + v * stride + u;
					var i10 = i00 + 1;
					var i01 = i00 + stride;
					var i11 = i01 + 1;

					triangles.Add(i00);
					triangles.Add(i10);
					triangles.Add(i11);

					triangles.Add(i00);
					triangles.Add(i11);
					triangles.Add(i01);
				}
			}
		}

		[Test]
		public void ApplyAsync_NullSharedMesh_CompletesCleanlyAndAddsNoCollider()
		{
			var go = Track(new GameObject("NullMeshHost"));
			var mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = null;

			LogAssert.Expect(LogType.Warning, new Regex(@"Skip VHACD\(NullMeshHost\)"));
			Assert.DoesNotThrow(() => DrainEnumerator(VHACD.ApplyAsync(new[] { mf })));
			Assert.AreEqual(0, go.GetComponents<MeshCollider>().Length);
		}

		private static TaskCompletionSource<HullData[]> PauseDecomposition(Mesh mesh)
		{
			var inFlight = (Dictionary<Mesh, Task<HullData[]>>)InFlightField.GetValue(null);
			var tcs = new TaskCompletionSource<HullData[]>();
			inFlight[mesh] = tcs.Task;

			// Force LoadFrameBudget to exhaust budget so ApplyAsync yields deterministically in Pass 2.
			var frame = 1;
			long ticks = 0;
			LoadFrameBudget.SetClockForTesting(() => frame, () => ticks, 1.0);
			_ = LoadFrameBudget.ElapsedInFrameMs;
			ticks = 100;
			return tcs;
		}

		[Test]
		public void MakeCollisionAsync_TargetDestroyedDuringDecomposition_SkipsRendererCleanup()
		{
			var model = Track(new GameObject("model"));
			model.AddComponent<SDFormat.Helper.Model>().isStatic = false;
			var go = Track(new GameObject("collision"));
			go.transform.SetParent(model.transform);
			var filter = go.AddComponent<MeshFilter>();
			filter.sharedMesh = CreateConcaveTestMesh();
			var pending = PauseDecomposition(filter.sharedMesh);
			var outer = SDFormat.Implement.Collision.MakeCollisionAsync(go);
			Assert.That(outer.MoveNext(), Is.True);
			var inner = (IEnumerator)outer.Current;
			Assert.That(inner.MoveNext(), Is.True);
			UE.Object.DestroyImmediate(go);
			pending.SetResult(Array.Empty<HullData>());
			DrainEnumerator(inner);
			Assert.That(outer.MoveNext(), Is.False);
		}

		[Test]
		public void ApplyAsync_GameObjectDestroyedMidAwait_CompletesWithoutException()
		{
			var mesh = CreateConcaveTestMesh("DestroyedMidAwaitMesh");
			var go = Track(new GameObject("DestroyedMidAwaitHost"));
			var mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = mesh;
			var tcs = PauseDecomposition(mesh);

			var routine = VHACD.ApplyAsync(new[] { mf });
			Assert.IsTrue(routine.MoveNext(), "ApplyAsync should yield while task is pending and frame budget is exhausted.");

			// Destroy the target GameObject while awaiting Pass 2.
			UE.Object.DestroyImmediate(go);
			tcs.SetResult(Array.Empty<HullData>());

			Assert.DoesNotThrow(() => DrainEnumerator(routine));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ApplyAsync_ReassignedFilterDoesNotReceiveOldColliderOrDisruptOtherConsumer(bool replace)
		{
			var mesh = CreateConcaveTestMesh();
			var reused = Track(new GameObject("reused")).AddComponent<MeshFilter>();
			var unchanged = Track(new GameObject("unchanged")).AddComponent<MeshFilter>();
			reused.sharedMesh = unchanged.sharedMesh = mesh;
			var pending = PauseDecomposition(mesh);
			var routine = VHACD.ApplyAsync(new[] { reused, unchanged });
			Assert.That(routine.MoveNext(), Is.True);
			reused.sharedMesh = replace ? CreateConcaveTestMesh() : null;
			pending.SetResult(Array.Empty<HullData>());
			LogAssert.Expect(LogType.Warning, "Skip VHACD(reused): sharedMesh changed during decomposition");
			LogAssert.Expect(LogType.Warning, new Regex(@"VHACD\(unchanged\): decomposition produced no hulls"));
			DrainEnumerator(routine);
			Assert.That(reused.GetComponents<MeshCollider>(), Is.Empty);
			Assert.That(unchanged.GetComponents<MeshCollider>().Length, Is.EqualTo(1));
			Assert.That(unchanged.GetComponent<MeshCollider>().sharedMesh, Is.SameAs(mesh));
		}

		[Test]
		public void ApplyAsync_CacheClearedDuringAnotherJob_FallsBackWithoutRemovingNewJob()
		{
			var cached = Track(new GameObject("cached")).AddComponent<MeshFilter>();
			var waiting = Track(new GameObject("waiting")).AddComponent<MeshFilter>();
			cached.sharedMesh = CreateConcaveTestMesh();
			waiting.sharedMesh = CreateConcaveTestMesh();
			var cache = (Dictionary<Mesh, List<Mesh>>)ResultCacheField.GetValue(null);
			cache[cached.sharedMesh] = new List<Mesh> { Track(new Mesh()) };
			var pending = PauseDecomposition(waiting.sharedMesh);
			var routine = VHACD.ApplyAsync(new[] { cached, waiting });
			Assert.That(routine.MoveNext(), Is.True);
			VHACD.ClearCache();
			var newer = PauseDecomposition(waiting.sharedMesh);
			pending.SetResult(new[] { new HullData { Volume = 0 } });
			LogAssert.Expect(LogType.Warning, new Regex(@"VHACD\(cached\): cached hulls were invalidated"));
			LogAssert.Expect(LogType.Warning, new Regex(@"VHACD\(waiting\): only degenerate hulls"));
			DrainEnumerator(routine);
			foreach (var filter in new[] { cached, waiting })
			{
				var collider = filter.GetComponent<MeshCollider>();
				Assert.That(collider.sharedMesh, Is.SameAs(filter.sharedMesh));
				Assert.That(collider.convex, Is.False);
			}
			var inFlight = (Dictionary<Mesh, Task<HullData[]>>)InFlightField.GetValue(null);
			Assert.That(inFlight[waiting.sharedMesh], Is.SameAs(newer.Task));
			newer.SetResult(Array.Empty<HullData>());
		}

		private static HullData Tetrahedron(float width)
		{
			return new HullData
			{
				Vertices = new[] { Vector3.zero, Vector3.right * width, Vector3.up, Vector3.forward },
				Triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
				Volume = width / 6.0
			};
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ApplyAsync_ClearSeparatesOverlappingJobsRegardlessOfCompletionOrder(bool oldFirst)
		{
			var mesh = CreateConcaveTestMesh();
			var a = Track(new GameObject("old")).AddComponent<MeshFilter>();
			var b = Track(new GameObject("new")).AddComponent<MeshFilter>();
			a.sharedMesh = b.sharedMesh = mesh;
			var old = PauseDecomposition(mesh);
			var first = VHACD.ApplyAsync(new[] { a });
			Assert.That(first.MoveNext(), Is.True);
			VHACD.ClearCache();
			var next = PauseDecomposition(mesh);
			var second = VHACD.ApplyAsync(new[] { b });
			Assert.That(second.MoveNext(), Is.True);
			old.SetResult(new[] { Tetrahedron(1) });
			next.SetResult(new[] { Tetrahedron(2) });
			DrainEnumerator(oldFirst ? first : second);
			DrainEnumerator(oldFirst ? second : first);
			var oldHull = Track(a.GetComponent<MeshCollider>().sharedMesh);
			var newHull = Track(b.GetComponent<MeshCollider>().sharedMesh);
			Assert.That(oldHull.bounds.size.x, Is.EqualTo(1f));
			Assert.That(newHull.bounds.size.x, Is.EqualTo(2f));
			var cache = (Dictionary<Mesh, List<Mesh>>)ResultCacheField.GetValue(null);
			Assert.That(cache[mesh], Is.EqualTo(new[] { newHull }));
		}

		[Test]
		public void ApplyAsync_MixedHullQuality_OnlyCachesCookableHulls()
		{
			var filter = Track(new GameObject("mixed")).AddComponent<MeshFilter>();
			filter.sharedMesh = CreateConcaveTestMesh();
			var pending = PauseDecomposition(filter.sharedMesh);
			var tetrahedron = Tetrahedron(1);
			pending.SetResult(new[]
			{
				new HullData { Volume = -1 },
				new HullData { Volume = 1, Vertices = new Vector3[3] },
				tetrahedron
			});
			DrainEnumerator(VHACD.ApplyAsync(new[] { filter }));
			var colliders = filter.GetComponents<MeshCollider>();
			Assert.That(colliders.Length, Is.EqualTo(1));
			var hull = Track(colliders[0].sharedMesh);
			Assert.That(colliders[0].convex, Is.True);
			Assert.That(hull.vertices, Is.EqualTo(tetrahedron.Vertices));
			var cache = (Dictionary<Mesh, List<Mesh>>)ResultCacheField.GetValue(null);
			Assert.That(cache[filter.sharedMesh], Is.EqualTo(new[] { hull }));
		}

		[Test]
		public void ApplyAsync_DestroyedCachedHull_EvictsDeadEntryAndRecomputesValidColliders()
		{
			var mesh = CreateConcaveTestMesh("CachedHullEvictionMesh");
			var go1 = Track(new GameObject("VhacdHost1"));
			var mf1 = go1.AddComponent<MeshFilter>();
			mf1.sharedMesh = mesh;

			DrainEnumerator(VHACD.ApplyAsync(new[] { mf1 }));

			var firstColliders = go1.GetComponents<MeshCollider>();
			Assert.Greater(firstColliders.Length, 0, "Expected convex hull colliders on first run.");

			var resultCache = (Dictionary<Mesh, List<Mesh>>)ResultCacheField.GetValue(null);
			Assert.IsTrue(resultCache.TryGetValue(mesh, out var cachedHulls), "Expected mesh hulls to be cached.");
			Assert.Greater(cachedHulls.Count, 0);

			// Simulate Resources.UnloadUnusedAssets destroying a cached hull mesh behind the cache.
			UE.Object.DestroyImmediate(cachedHulls[0]);
			Assert.IsTrue(cachedHulls[0] == null);

			var go2 = Track(new GameObject("VhacdHost2"));
			var mf2 = go2.AddComponent<MeshFilter>();
			mf2.sharedMesh = mesh;

			DrainEnumerator(VHACD.ApplyAsync(new[] { mf2 }));

			var secondColliders = go2.GetComponents<MeshCollider>();
			Assert.Greater(secondColliders.Length, 0, "Expected recomputed colliders after stale cache eviction.");
			foreach (var col in secondColliders)
			{
				Assert.IsTrue(col.sharedMesh != null, "Recomputed MeshCollider must reference a live non-null Mesh.");
			}
		}

		[Test]
		public void ClearCache_ClearsResultCacheInFlightAndConvexMeshes()
		{
			var resultCache = (Dictionary<Mesh, List<Mesh>>)ResultCacheField.GetValue(null);
			var inFlight = (Dictionary<Mesh, Task<HullData[]>>)InFlightField.GetValue(null);
			var convexMeshes = (Dictionary<Mesh, bool>)ConvexMeshesField.GetValue(null);

			var mesh = Track(new Mesh { name = "ClearCacheDummy" });
			var hull = Track(new Mesh { name = "ClearCacheHull" });

			resultCache[mesh] = new List<Mesh> { hull };
			inFlight[mesh] = Task.FromResult(Array.Empty<HullData>());
			convexMeshes[mesh] = false;

			VHACD.ClearCache();

			Assert.AreEqual(0, resultCache.Count);
			Assert.AreEqual(0, inFlight.Count);
			Assert.AreEqual(0, convexMeshes.Count);
		}

		[Test]
		public void ApplyAsync_DisposedMidAwait_CleansUpOwnedInFlightEntry()
		{
			var mesh = CreateConcaveTestMesh("DisposedMidAwaitMesh");
			var go = Track(new GameObject("DisposedMidAwaitHost"));
			var mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = mesh;

			var frame = 1;
			long ticks = 0;
			LoadFrameBudget.SetClockForTesting(() => frame, () => ticks, 1.0);
			_ = LoadFrameBudget.ElapsedInFrameMs;
			ticks = 100;

			var routine = VHACD.ApplyAsync(new[] { mf });
			routine.MoveNext();
			(routine as IDisposable)?.Dispose();

			var inFlight = (Dictionary<Mesh, Task<HullData[]>>)InFlightField.GetValue(null);
			Assert.IsFalse(inFlight.ContainsKey(mesh), "Disposing ApplyAsync mid-await must clean up owned _inFlight entry.");
		}
	}

	[TestFixture]
	public class MeshCacheResilienceTests
	{
		private static readonly FieldInfo MeshCacheField =
			typeof(MeshLoader).GetField("MeshCache", BindingFlags.Static | BindingFlags.NonPublic);
		private static readonly MethodInfo IsMeshCachedMethod =
			typeof(MeshLoader).GetMethod("IsMeshCached", BindingFlags.Static | BindingFlags.NonPublic);

		private readonly List<string> _keysToClean = new();
		private readonly List<GameObject> _objectsToClean = new();

		[TearDown]
		public void TearDown()
		{
			if (MeshCacheField?.GetValue(null) is Dictionary<string, GameObject> cache)
			{
				foreach (var key in _keysToClean)
				{
					cache.Remove(key);
				}
			}
			_keysToClean.Clear();

			for (var i = _objectsToClean.Count - 1; i >= 0; i--)
			{
				if (_objectsToClean[i] != null)
				{
					UE.Object.DestroyImmediate(_objectsToClean[i]);
				}
			}
			_objectsToClean.Clear();
		}

		[Test]
		public void IsMeshCached_DestroyedGameObject_ReturnsFalseAndEvictsEntry()
		{
			Assert.IsNotNull(MeshCacheField, "MeshLoader.MeshCache field should exist when ENABLE_MESH_CACHE is enabled.");
			Assert.IsNotNull(IsMeshCachedMethod, "MeshLoader.IsMeshCached method should exist.");

			var cache = (Dictionary<string, GameObject>)MeshCacheField.GetValue(null);
			var key = "test::destroyed-cache-entry::" + Guid.NewGuid().ToString("N");
			_keysToClean.Add(key);

			var cachedObj = new GameObject("CachedMeshStub");
			_objectsToClean.Add(cachedObj);
			cache[key] = cachedObj;

			var beforeDestroy = (bool)IsMeshCachedMethod.Invoke(null, new object[] { key });
			Assert.IsTrue(beforeDestroy);

			UE.Object.DestroyImmediate(cachedObj);

			var afterDestroy = (bool)IsMeshCachedMethod.Invoke(null, new object[] { key });
			Assert.IsFalse(afterDestroy, "IsMeshCached must return false for a destroyed GameObject.");
			Assert.IsFalse(cache.ContainsKey(key), "Dead entry must be evicted from MeshCache.");
		}
	}

	[TestFixture]
	public class ProceduralMeshPlaneTests
	{
		private readonly List<Mesh> _createdMeshes = new();

		[TearDown]
		public void TearDown()
		{
			for (var i = _createdMeshes.Count - 1; i >= 0; i--)
			{
				if (_createdMeshes[i] != null)
				{
					UE.Object.DestroyImmediate(_createdMeshes[i]);
				}
			}
			_createdMeshes.Clear();
		}

		private Mesh Track(Mesh mesh)
		{
			_createdMeshes.Add(mesh);
			return mesh;
		}

		[Test]
		public void CreatePlane_NonUnitUpNormal_ProducesUnitNormalsAndMatchesUnitUpGeometry()
		{
			var meshScaled = Track(ProceduralMesh.CreatePlane(2f, 3f, new Vector3(0f, 5f, 0f), 4, 4));
			var meshUnit = Track(ProceduralMesh.CreatePlane(2f, 3f, Vector3.up, 4, 4));

			Assert.AreEqual(meshUnit.vertexCount, meshScaled.vertexCount);
			Assert.Greater(meshScaled.vertexCount, 0);

			var scaledNormals = meshScaled.normals;
			var scaledVerts = meshScaled.vertices;
			var unitVerts = meshUnit.vertices;

			for (var i = 0; i < meshScaled.vertexCount; i++)
			{
				Assert.AreEqual(1f, scaledNormals[i].magnitude, 1e-5f);
				Assert.Less(Vector3.Distance(Vector3.up, scaledNormals[i]), 1e-5f);
				Assert.Less(Vector3.Distance(unitVerts[i], scaledVerts[i]), 1e-5f);
			}
		}

		[Test]
		public void CreatePlane_DiagonalNonUnitNormal_ProducesUnitNormalsAndPerpendicularVertices()
		{
			var inputNormal = new Vector3(0f, 3f, 4f);
			var expectedNormal = new Vector3(0f, 0.6f, 0.8f);
			var mesh = Track(ProceduralMesh.CreatePlane(2f, 4f, inputNormal, 4, 4));

			Assert.Greater(mesh.vertexCount, 0);
			Assert.Greater(mesh.bounds.size.magnitude, 1f);

			var normals = mesh.normals;
			var vertices = mesh.vertices;
			for (var i = 0; i < mesh.vertexCount; i++)
			{
				Assert.AreEqual(1f, normals[i].magnitude, 1e-5f);
				Assert.Less(Vector3.Distance(expectedNormal, normals[i]), 1e-5f);
				Assert.AreEqual(0f, Vector3.Dot(vertices[i], expectedNormal), 1e-4f,
					"Every vertex must lie in the plane perpendicular to the normal.");
			}
		}

		[Test]
		public void CreatePlane_ZeroNormal_FallsBackToUpWithUnitNormals()
		{
			var mesh = Track(ProceduralMesh.CreatePlane(1f, 1f, Vector3.zero, 3, 3));

			Assert.Greater(mesh.vertexCount, 0);
			var normals = mesh.normals;
			var vertices = mesh.vertices;
			for (var i = 0; i < mesh.vertexCount; i++)
			{
				Assert.AreEqual(1f, normals[i].magnitude, 1e-5f);
				Assert.Less(Vector3.Distance(Vector3.up, normals[i]), 1e-5f);
				Assert.AreEqual(0f, vertices[i].y, 1e-5f);
			}
		}

		[Test]
		public void CreatePlane_DownNormal_ProducesValidInvertedPlane()
		{
			var mesh = Track(ProceduralMesh.CreatePlane(2f, 2f, Vector3.down, 3, 3));

			Assert.Greater(mesh.vertexCount, 0);
			Assert.AreEqual(2f, mesh.bounds.size.x, 1e-4f);
			Assert.AreEqual(2f, mesh.bounds.size.z, 1e-4f);

			var normals = mesh.normals;
			var vertices = mesh.vertices;
			for (var i = 0; i < mesh.vertexCount; i++)
			{
				Assert.AreEqual(1f, normals[i].magnitude, 1e-5f);
				Assert.Less(Vector3.Distance(Vector3.down, normals[i]), 1e-5f);
				Assert.AreEqual(0f, vertices[i].y, 1e-5f);
			}
		}

		[Test]
		public void CreatePlane_DownThenUpNormalSameResolution_DoesNotCollideInCache()
		{
			var downMesh = Track(ProceduralMesh.CreatePlane(2f, 2f, Vector3.down, 5, 5));
			var upMesh = Track(ProceduralMesh.CreatePlane(2f, 2f, Vector3.up, 5, 5));

			foreach (var n in downMesh.normals)
			{
				Assert.Less(Vector3.Distance(Vector3.down, n), 1e-5f);
			}

			foreach (var n in upMesh.normals)
			{
				Assert.Less(Vector3.Distance(Vector3.up, n), 1e-5f);
			}
		}
	}
}

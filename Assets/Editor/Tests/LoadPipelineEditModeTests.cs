/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Lge.Vhacd;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using Helper = SDFormat.Helper;
using Object = UnityEngine.Object;

namespace CLOiSim.Tests.EditMode
{
	internal static class LoadPipelineTestUtil
	{
		private const BindingFlags InstanceFlags = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

		// EditMode does not run Awake()/Start() of the SDF helpers, so they are invoked explicitly.
		public static void InvokeLifecycle(Component component, Type declaringType, string methodName)
		{
			var method = declaringType.GetMethod(methodName, InstanceFlags, null, Type.EmptyTypes, null);
			Assert.That(method, Is.Not.Null, $"{declaringType.Name}.{methodName}() not found");
			method.Invoke(component, null);
		}

		public static T GetField<T>(object target, string fieldName)
		{
			var field = target.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{fieldName} not found");
			return (T)field.GetValue(target);
		}

		/// <summary>Runs a coroutine to completion outside the player loop.</summary>
		public static void Drive(IEnumerator routine, double timeoutSeconds = 60.0)
		{
			var stopwatch = Stopwatch.StartNew();
			var runner = LoadFrameBudget.RunInline(routine, () => false);
			while (runner.MoveNext())
			{
				if (stopwatch.Elapsed.TotalSeconds > timeoutSeconds)
				{
					Assert.Fail($"Coroutine did not finish within {timeoutSeconds}s");
				}
				Thread.Sleep(1);
			}
		}

		/// <summary>
		/// Closed axis-aligned box whose faces are subdivided into a grid (6 * (n + 1)^2 vertices), consistently wound.
		/// </summary>
		public static void AppendGridBox(List<Vector3> vertices, List<int> triangles, Vector3 center, Vector3 size, int subdivisions)
		{
			var faces = new (Vector3 normal, Vector3 u, Vector3 v)[]
			{
				(Vector3.right, Vector3.up, Vector3.forward),
				(Vector3.left, Vector3.forward, Vector3.up),
				(Vector3.up, Vector3.forward, Vector3.right),
				(Vector3.down, Vector3.right, Vector3.forward),
				(Vector3.forward, Vector3.right, Vector3.up),
				(Vector3.back, Vector3.up, Vector3.right),
			};

			var half = size * 0.5f;
			foreach (var (normal, u, v) in faces)
			{
				var origin = center + Vector3.Scale(normal, half) - Vector3.Scale(u, half) - Vector3.Scale(v, half);
				var spanU = Vector3.Scale(u, size);
				var spanV = Vector3.Scale(v, size);
				var start = vertices.Count;

				for (var j = 0; j <= subdivisions; j++)
				{
					for (var i = 0; i <= subdivisions; i++)
					{
						vertices.Add(origin + spanU * ((float)i / subdivisions) + spanV * ((float)j / subdivisions));
					}
				}

				var stride = subdivisions + 1;
				for (var j = 0; j < subdivisions; j++)
				{
					for (var i = 0; i < subdivisions; i++)
					{
						var a = start + j * stride + i;
						var b = a + 1;
						var c = a + stride + 1;
						var d = a + stride;
						triangles.AddRange(new[] { a, b, c, a, c, d });
					}
				}
			}
		}

		public static Mesh CreateMesh(string name, List<Vector3> vertices, List<int> triangles)
		{
			var mesh = new Mesh { name = name };
			mesh.SetVertices(vertices);
			mesh.SetTriangles(triangles, 0);
			mesh.RecalculateBounds();
			return mesh;
		}

		public static Mesh CreateGridBox(int subdivisions)
		{
			var vertices = new List<Vector3>();
			var triangles = new List<int>();
			AppendGridBox(vertices, triangles, Vector3.zero, Vector3.one, subdivisions);
			return CreateMesh("grid-box", vertices, triangles);
		}

		// Two separate boxes: far from convex (mesh volume ~2/7 of its hull).
		public static Mesh CreateDumbbell()
		{
			var vertices = new List<Vector3>();
			var triangles = new List<int>();
			AppendGridBox(vertices, triangles, new Vector3(-3f, 0f, 0f), Vector3.one, 8);
			AppendGridBox(vertices, triangles, new Vector3(3f, 0f, 0f), Vector3.one, 8);
			return CreateMesh("dumbbell", vertices, triangles);
		}

		public static Mesh CreateFlatGrid(int subdivisions)
		{
			var vertices = new List<Vector3>();
			var triangles = new List<int>();
			for (var j = 0; j <= subdivisions; j++)
			{
				for (var i = 0; i <= subdivisions; i++)
				{
					vertices.Add(new Vector3((float)i / subdivisions, 0f, (float)j / subdivisions));
				}
			}

			var stride = subdivisions + 1;
			for (var j = 0; j < subdivisions; j++)
			{
				for (var i = 0; i < subdivisions; i++)
				{
					var a = j * stride + i;
					triangles.AddRange(new[] { a, a + stride, a + stride + 1, a, a + stride + 1, a + 1 });
				}
			}
			return CreateMesh("flat-grid", vertices, triangles);
		}
	}

	public class ModelImportCompletionTests
	{
		private GameObject _worldRoot;

		[SetUp]
		public void SetUp()
		{
			_worldRoot = new GameObject("world-root");
		}

		[TearDown]
		public void TearDown()
		{
			Object.DestroyImmediate(_worldRoot);
		}

		private Helper.Model CreateModel(bool isStatic = false)
		{
			var modelObject = new GameObject("model");
			modelObject.transform.SetParent(_worldRoot.transform, false);
			var model = modelObject.AddComponent<Helper.Model>();
			model.isStatic = isStatic;
			LoadPipelineTestUtil.InvokeLifecycle(model, typeof(Helper.Base), "Awake");
			return model;
		}

		private static Helper.Link CreateLink(Helper.Model model, string name, float? mass)
		{
			var linkObject = new GameObject(name);
			linkObject.transform.SetParent(model.transform, false);
			var link = linkObject.AddComponent<Helper.Link>();
			LoadPipelineTestUtil.InvokeLifecycle(link, typeof(Helper.Link), "Awake");

			if (mass.HasValue)
			{
				// Same state as after Import.Link: link bodies stay disabled until SpecifyPose().
				var body = linkObject.AddComponent<ArticulationBody>();
				body.mass = mass.Value;
				body.enabled = false;
			}
			return link;
		}

		// Same as AfterImportModel() for a non-static root model with link bodies.
		private static ArticulationBody AddRootBody(Helper.Model model, float mass = 1f)
		{
			var body = model.gameObject.AddComponent<ArticulationBody>();
			body.mass = mass;
			body.enabled = false;
			return body;
		}

		[Test]
		public void OnImportCompleted_ArticulatedModel_SetsHasRootArticulationBodyAndKeepsAllBodies()
		{
			var model = CreateModel();
			CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			AddRootBody(model);

			model.OnImportCompleted();

			Assert.That(model.hasRootArticulationBody, Is.True);
			Assert.That(model.GetComponentsInChildren<ArticulationBody>(true).Length, Is.EqualTo(3));
			Assert.That(model.GetComponent<NavMeshObstacle>(), Is.Not.Null);
		}

		[Test]
		public void OnImportCompleted_SingleLinkWithRootBody_KeepsBothBodies()
		{
			var model = CreateModel();
			CreateLink(model, "body", 1f);
			AddRootBody(model);

			model.OnImportCompleted();

			Assert.That(model.hasRootArticulationBody, Is.True);
			Assert.That(model.GetComponentsInChildren<ArticulationBody>(true).Length, Is.EqualTo(2));
		}

		[Test]
		public void OnImportCompleted_ModelWithoutBodies_HasNoRootArticulationBody()
		{
			var model = CreateModel();
			CreateLink(model, "visual_only", null);

			model.OnImportCompleted();

			Assert.That(model.hasRootArticulationBody, Is.False);
			Assert.That(model.GetComponent<NavMeshObstacle>(), Is.Null);
		}

		[Test]
		public void OnImportCompleted_StaticModel_MarksChildrenStaticWithoutObstacle()
		{
			var model = CreateModel(isStatic: true);
			var link = CreateLink(model, "ground", null);

			model.OnImportCompleted();

			Assert.That(model.gameObject.isStatic, Is.True);
			Assert.That(link.gameObject.isStatic, Is.True);
			Assert.That(model.hasRootArticulationBody, Is.False);
			Assert.That(model.GetComponent<NavMeshObstacle>(), Is.Null);
		}

		// Start() can run in the middle of a multi-frame import, so it must not apply the model setup itself.
		[Test]
		public void Start_DoesNotApplyImportSetup()
		{
			var model = CreateModel();
			CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			AddRootBody(model);

			LoadPipelineTestUtil.InvokeLifecycle(model, typeof(Helper.Model), "Start");

			Assert.That(model.hasRootArticulationBody, Is.False);
			Assert.That(model.GetComponent<NavMeshObstacle>(), Is.Null);
		}

		[Test]
		public void ResolveArticulationBodies_IsIdempotentAndFindsOwnAndParentBody()
		{
			var model = CreateModel();
			var link = CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			var rootBody = AddRootBody(model);

			link.ResolveArticulationBodies();
			link.ResolveArticulationBodies();

			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(link, "_artBody"), Is.SameAs(link.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(link, "_parentArtBody"), Is.SameAs(rootBody));
			Assert.That(LoadPipelineTestUtil.GetField<float>(link, "_totalMass"), Is.EqualTo(6f).Within(1e-5f));
		}

		[Test]
		public void CompleteModelHelpers_AppliesVisualShadowModeAndModelSetup()
		{
			var model = CreateModel();
			var link = CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			AddRootBody(model);

			var visualObject = new GameObject("visual");
			visualObject.transform.SetParent(link.transform, false);
			var visual = visualObject.AddComponent<Helper.Visual>();
			visual.isCastingShadow = false;
			var meshObject = new GameObject("mesh");
			meshObject.transform.SetParent(visualObject.transform, false);
			var renderer = meshObject.AddComponent<MeshRenderer>();
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
			renderer.receiveShadows = true;

			var method = typeof(SDFormat.Import.Loader).GetMethod("CompleteModelHelpers", BindingFlags.NonPublic | BindingFlags.Static);
			Assert.That(method, Is.Not.Null);
			method.Invoke(null, new object[] { model.gameObject });

			Assert.That(renderer.shadowCastingMode, Is.EqualTo(UnityEngine.Rendering.ShadowCastingMode.Off));
			Assert.That(renderer.receiveShadows, Is.False);
			Assert.That(model.hasRootArticulationBody, Is.True);
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(link, "_artBody"), Is.SameAs(link.GetComponent<ArticulationBody>()));
		}
	}

	public class LoadFrameBudgetRunInlineTests
	{
		private static int CountYields(IEnumerator runner, List<object> yielded = null)
		{
			var count = 0;
			while (runner.MoveNext())
			{
				yielded?.Add(runner.Current);
				count++;
			}
			return count;
		}

		private static IEnumerator Step(List<string> log, string name, IEnumerator inner = null)
		{
			log.Add(name + ":begin");
			if (inner != null)
			{
				yield return inner;
			}
			log.Add(name + ":end");
		}

		[Test]
		public void NestedCoroutines_RunInOrderWithoutYieldingFrames()
		{
			var log = new List<string>();
			IEnumerator Root()
			{
				yield return Step(log, "a", Step(log, "a1"));
				yield return Step(log, "b");
			}

			var yields = CountYields(LoadFrameBudget.RunInline(Root(), () => false));

			Assert.That(yields, Is.Zero);
			Assert.That(log, Is.EqualTo(new[] { "a:begin", "a1:begin", "a1:end", "a:end", "b:begin", "b:end" }));
		}

		[Test]
		public void NonEnumeratorValues_ArePassedThroughInOrder()
		{
			var marker = new object();
			IEnumerator Inner()
			{
				yield return null;
				yield return marker;
			}
			IEnumerator Root()
			{
				yield return Inner();
			}

			var yielded = new List<object>();
			CountYields(LoadFrameBudget.RunInline(Root(), () => false), yielded);

			Assert.That(yielded, Is.EqualTo(new[] { null, marker }));
		}

		[Test]
		public void CustomYieldInstruction_IsPolledOncePerFrame()
		{
			var polls = 0;
			IEnumerator Root()
			{
				yield return new WaitUntil(() => ++polls >= 3);
			}

			var yields = CountYields(LoadFrameBudget.RunInline(Root(), () => false));

			Assert.That(polls, Is.EqualTo(3));
			Assert.That(yields, Is.EqualTo(2));
		}

		[Test]
		public void OverBudget_YieldsOneFrameAfterEachFinishedCoroutine()
		{
			var log = new List<string>();
			IEnumerator Root()
			{
				yield return Step(log, "a");
				yield return Step(log, "b");
			}

			// a, b and the root itself finish.
			Assert.That(CountYields(LoadFrameBudget.RunInline(Root(), () => true)), Is.EqualTo(3));
		}

		[Test]
		public void Exception_PropagatesAndRunsFinallyOfUnfinishedParents()
		{
			var parentFinallyRan = false;
			IEnumerator Failing()
			{
				yield return null;
				throw new InvalidOperationException("boom");
			}
			IEnumerator Parent()
			{
				try
				{
					yield return Failing();
				}
				finally
				{
					parentFinallyRan = true;
				}
			}

			var runner = LoadFrameBudget.RunInline(Parent(), () => false);
			Assert.Throws<InvalidOperationException>(() => CountYields(runner));
			Assert.That(parentFinallyRan, Is.True);
		}

		[Test]
		public void Dispose_RunsFinallyOfSuspendedNestedCoroutines()
		{
			var innerFinallyRan = false;
			IEnumerator Inner()
			{
				try
				{
					yield return null;
				}
				finally
				{
					innerFinallyRan = true;
				}
			}
			IEnumerator Root()
			{
				yield return Inner();
			}

			var runner = LoadFrameBudget.RunInline(Root(), () => false);
			Assert.That(runner.MoveNext(), Is.True);
			((IDisposable)runner).Dispose();

			Assert.That(innerFinallyRan, Is.True);
		}
	}

	public class VHACDApplyAsyncTests
	{
		private readonly List<Object> _created = new();
		private VhacdParameters _savedParams;
		private string _cacheDirectory;

		[SetUp]
		public void SetUp()
		{
			_savedParams = VHACD.Params;
			VHACD.SetDiskCache(null);
			VHACD.ClearCache();
		}

		[TearDown]
		public void TearDown()
		{
			VHACD.Params = _savedParams;
			VHACD.ResetDiskCache();
			VHACD.ClearCache();

			foreach (var item in _created)
			{
				if (item != null)
				{
					Object.DestroyImmediate(item);
				}
			}
			_created.Clear();

			if (!string.IsNullOrEmpty(_cacheDirectory) && Directory.Exists(_cacheDirectory))
			{
				Directory.Delete(_cacheDirectory, true);
			}
		}

		private MeshFilter CreateMeshObject(Mesh mesh)
		{
			var gameObject = new GameObject(mesh.name);
			_created.Add(gameObject);
			_created.Add(mesh);
			var meshFilter = gameObject.AddComponent<MeshFilter>();
			meshFilter.sharedMesh = mesh;
			return meshFilter;
		}

		private static MeshCollider[] Apply(params MeshFilter[] meshFilters)
		{
			LoadPipelineTestUtil.Drive(VHACD.ApplyAsync(meshFilters));
			return meshFilters.SelectMany(item => item.GetComponents<MeshCollider>()).ToArray();
		}

		// A low error threshold so that V-HACD splits the two separate boxes reliably.
		private static void UseStrictDecomposition()
		{
			var parameters = VHACD.Params;
			parameters.MinimumVolumePercentErrorAllowed = 1.0;
			VHACD.Params = parameters;
		}

		[Test]
		public void LowPolyMesh_KeepsTriangleMeshCollider()
		{
			var mesh = LoadPipelineTestUtil.CreateGridBox(1);
			Assume.That(mesh.vertexCount, Is.LessThan(255));

			var colliders = Apply(CreateMeshObject(mesh));

			Assert.That(colliders.Length, Is.EqualTo(1));
			Assert.That(colliders[0].sharedMesh, Is.SameAs(mesh));
			Assert.That(colliders[0].convex, Is.False);
		}

		[Test]
		public void DegenerateMesh_KeepsTriangleMeshCollider()
		{
			var mesh = LoadPipelineTestUtil.CreateFlatGrid(20);
			Assume.That(mesh.vertexCount, Is.GreaterThanOrEqualTo(255));

			var colliders = Apply(CreateMeshObject(mesh));

			Assert.That(colliders.Length, Is.EqualTo(1));
			Assert.That(colliders[0].sharedMesh, Is.SameAs(mesh));
			Assert.That(colliders[0].convex, Is.False);
		}

		[Test]
		public void ConvexMesh_SkipsDecompositionAndUsesConvexCollider()
		{
			var mesh = LoadPipelineTestUtil.CreateGridBox(8);
			Assume.That(mesh.vertexCount, Is.GreaterThanOrEqualTo(255));

			var colliders = Apply(CreateMeshObject(mesh));

			Assert.That(colliders.Length, Is.EqualTo(1));
			Assert.That(colliders[0].sharedMesh, Is.SameAs(mesh), "a convex mesh should be its own single hull");
			Assert.That(colliders[0].convex, Is.True);
		}

		[Test]
		public void ConcaveMesh_IsDecomposedIntoConvexHulls()
		{
			UseStrictDecomposition();
			var mesh = LoadPipelineTestUtil.CreateDumbbell();

			var colliders = Apply(CreateMeshObject(mesh));

			Assert.That(colliders.Length, Is.GreaterThanOrEqualTo(2));
			Assert.That(colliders.All(item => item.convex), Is.True);
			Assert.That(colliders.All(item => item.sharedMesh != mesh), Is.True);
		}

		[Test]
		public void SharedMesh_IsDecomposedOnceAndReusedForEveryFilter()
		{
			UseStrictDecomposition();
			var mesh = LoadPipelineTestUtil.CreateDumbbell();
			var first = CreateMeshObject(mesh);
			var second = CreateMeshObject(mesh);

			Apply(first, second);

			var firstHulls = first.GetComponents<MeshCollider>().Select(item => item.sharedMesh).ToArray();
			var secondHulls = second.GetComponents<MeshCollider>().Select(item => item.sharedMesh).ToArray();
			Assert.That(firstHulls.Length, Is.GreaterThanOrEqualTo(2));
			Assert.That(secondHulls, Is.EqualTo(firstHulls), "both filters should reference the same hull meshes");
		}

		[Test]
		public void Decomposition_IsStoredInDiskCacheAndReloaded()
		{
			UseStrictDecomposition();
			_cacheDirectory = Path.Combine(Path.GetTempPath(), "cloisim-vhacd-test-" + Guid.NewGuid().ToString("N"));
			VHACD.SetDiskCache(new VhacdCache(_cacheDirectory));

			var mesh = LoadPipelineTestUtil.CreateDumbbell();
			var hullCount = Apply(CreateMeshObject(mesh)).Length;
			Assert.That(Directory.GetFiles(_cacheDirectory, "*.bin", SearchOption.AllDirectories).Length, Is.EqualTo(1));

			// Drop the in-memory results: the next run has to come from the disk cache.
			VHACD.ClearCache();
			var reloaded = Apply(CreateMeshObject(LoadPipelineTestUtil.CreateDumbbell()));

			Assert.That(reloaded.Length, Is.EqualTo(hullCount));
			Assert.That(reloaded.All(item => item.convex), Is.True);
		}
	}
}

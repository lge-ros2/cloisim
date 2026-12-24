/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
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

		public sealed class WorldScope : IDisposable
		{
			private static readonly FieldInfo Instance = typeof(Main).GetField("_instance",
				BindingFlags.NonPublic | BindingFlags.Static);
			private readonly object _previous = Instance.GetValue(null);

			public WorldScope(GameObject world, GameObject host)
			{
				var main = host.AddComponent<Main>();
				typeof(Main).GetField("_worldRoot", InstanceFlags).SetValue(main, world);
				Instance.SetValue(null, main);
			}

			public void Dispose()
			{
				Instance.SetValue(null, _previous);
				GC.SuppressFinalize(this);
			}
		}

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
		private readonly List<Object> _created = new();

		[SetUp]
		public void SetUp()
		{
			_worldRoot = new GameObject("world-root");
		}

		[TearDown]
		public void TearDown()
		{
			Helper.DetachedIslandUtil.ClearDetachedSubtrees();

			foreach (var item in _created)
			{
				if (item is GameObject go && go != null)
				{
					foreach (var body in go.GetComponentsInChildren<ArticulationBody>(true))
					{
						body.enabled = false;
					}
				}
				if (item != null)
				{
					Object.DestroyImmediate(item);
				}
			}
			_created.Clear();

			if (_worldRoot != null)
			{
				foreach (var body in _worldRoot.GetComponentsInChildren<ArticulationBody>(true))
				{
					body.enabled = false;
				}
				Object.DestroyImmediate(_worldRoot);
			}
		}

		private Mesh CreateTrackedBoxMesh(string name, Vector3 size)
		{
			var vertices = new List<Vector3>();
			var triangles = new List<int>();
			LoadPipelineTestUtil.AppendGridBox(vertices, triangles, Vector3.zero, size, 1);
			var mesh = LoadPipelineTestUtil.CreateMesh(name, vertices, triangles);
			_created.Add(mesh);
			return mesh;
		}

		private MeshRenderer AttachBoxRenderer(Transform parent, string name, Vector3 size, string tag = null)
		{
			var go = new GameObject(name);
			if (!string.IsNullOrEmpty(tag))
			{
				go.tag = tag;
			}
			go.transform.SetParent(parent, false);
			var filter = go.AddComponent<MeshFilter>();
			filter.sharedMesh = CreateTrackedBoxMesh(name + "-mesh", size);
			return go.AddComponent<MeshRenderer>();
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

		[Test]
		public void OnImportCompleted_ArticulatedRobotWithDisabledBodies_SetsCarveOnlyStationaryFalse()
		{
			var model = CreateModel();
			CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			var rootBody = AddRootBody(model);
			Assert.That(rootBody.index, Is.EqualTo(-1), "Precondition: disabled ArticulationBody reports index == -1.");

			model.OnImportCompleted();

			var obstacle = model.GetComponent<NavMeshObstacle>();
			Assert.That(model.hasRootArticulationBody, Is.True);
			Assert.That(obstacle, Is.Not.Null);
			Assert.That(obstacle.carveOnlyStationary, Is.False);
		}

		[Test]
		public void OnImportCompleted_SingleLinkWithDisabledBodies_SetsCarveOnlyStationaryTrue()
		{
			var model = CreateModel();
			CreateLink(model, "body", 1f);
			var rootBody = AddRootBody(model);
			Assert.That(rootBody.index, Is.EqualTo(-1));

			model.OnImportCompleted();

			var obstacle = model.GetComponent<NavMeshObstacle>();
			Assert.That(model.hasRootArticulationBody, Is.True);
			Assert.That(obstacle, Is.Not.Null);
			Assert.That(obstacle.carveOnlyStationary, Is.True);
		}

		[Test]
		public void OnImportCompleted_RootBodyWithoutChildLinkBodies_DestroysUnusedRootBodyEvenWhenDisabled()
		{
			var model = CreateModel();
			CreateLink(model, "visual_only", null);
			var rootBody = AddRootBody(model);
			Assert.That(rootBody.index, Is.EqualTo(-1));

			model.OnImportCompleted();

			Assert.That(model.hasRootArticulationBody, Is.False);
			Assert.That(model.GetComponent<ArticulationBody>(), Is.Null);
			Assert.That(model.GetComponent<NavMeshObstacle>(), Is.Null);
		}

		[Test]
		public void OnImportCompleted_CalledTwice_DoesNotAddDuplicateNavMeshObstacle()
		{
			var model = CreateModel();
			CreateLink(model, "base_link", 2f);
			CreateLink(model, "arm_link", 3f);
			AddRootBody(model);

			model.OnImportCompleted();
			model.OnImportCompleted();

			Assert.That(model.GetComponents<NavMeshObstacle>().Length, Is.EqualTo(1));
		}

		[Test]
		public void OnImportCompleted_ExcludesCollisionRenderersFromNavMeshObstacleBounds()
		{
			var model = CreateModel();
			var link = CreateLink(model, "base_link", 2f);
			AddRootBody(model);

			AttachBoxRenderer(link.transform, "visual", new Vector3(1f, 1f, 1f));
			var collisionRoot = new GameObject("collision") { tag = TagNames.Collision };
			collisionRoot.transform.SetParent(link.transform, false);
			AttachBoxRenderer(collisionRoot.transform, "collision_mesh", new Vector3(10f, 10f, 10f));

			model.OnImportCompleted();

			var obstacle = model.GetComponent<NavMeshObstacle>();
			Assert.That(obstacle, Is.Not.Null);
			Assert.That(obstacle.size.x, Is.EqualTo(1f).Within(1e-3f));
			Assert.That(obstacle.size.y, Is.EqualTo(1f).Within(1e-3f));
			Assert.That(obstacle.size.z, Is.EqualTo(1f).Within(1e-3f));
		}

		[Test]
		public void SpecifyPose_AfterJointReparenting_RefreshesLinkParentReferencesAndObstacleBounds()
		{
			var model = CreateModel();
			var linkA = CreateLink(model, "linkA", 2f);
			var linkB = CreateLink(model, "linkB", 3f);
			linkA.tag = TagNames.Link;
			linkB.tag = TagNames.Link;
			AddRootBody(model, 1f);

			AttachBoxRenderer(linkA.transform, "visualA", Vector3.one);
			AttachBoxRenderer(linkB.transform, "visualB", Vector3.one);

			// Simulate CompleteModelHelpers running before ImportJoint and SpecifyPose.
			linkA.ResolveArticulationBodies();
			linkB.ResolveArticulationBodies();
			model.OnImportCompleted();
			Assert.That(LoadPipelineTestUtil.GetField<Helper.Link>(linkB, "_parentLink"), Is.Null);
			Assert.That(LoadPipelineTestUtil.GetField<bool>(linkB, "_isParentLinkModel"), Is.False);

			// Simulate ImportJoint reparenting linkB under linkA and posing linkB at SDF X=3 (Unity Z=3).
			linkB.transform.SetParent(linkA.transform, false);
			linkB.Pose = new SDFormat.Math.Pose3d(3, 0, 0, 0, 0, 0);

			SDFormat.Import.Util.SpecifyPose(model.gameObject);

			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(linkB, "_artBody"), Is.SameAs(linkB.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(linkB, "_parentArtBody"), Is.SameAs(linkA.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<Helper.Link>(linkB, "_parentLink"), Is.SameAs(linkA));
			Assert.That(LoadPipelineTestUtil.GetField<bool>(linkB, "_isParentLinkModel"), Is.True);
			Assert.That(LoadPipelineTestUtil.GetField<float>(linkB, "_totalMass"), Is.EqualTo(6f).Within(1e-5f));

			Assert.That(model.GetComponents<NavMeshObstacle>().Length, Is.EqualTo(1));
			var obstacle = model.GetComponent<NavMeshObstacle>();
			Assert.That(obstacle.carveOnlyStationary, Is.False);
			Assert.That(obstacle.size.z, Is.EqualTo(4f).Within(1e-3f));
		}

		[Test]
		public void SpecifyPose_AfterFixedJointLeafBodyDestroyed_UpdatesLeafArtBodyTotalMassAndCarveFlag()
		{
			var model = CreateModel();
			var baseLink = CreateLink(model, "base_link", 2f);
			var leafLink = CreateLink(model, "leaf_link", 5f);
			baseLink.tag = TagNames.Link;
			leafLink.tag = TagNames.Link;
			var rootBody = AddRootBody(model, 1f);

			baseLink.ResolveArticulationBodies();
			leafLink.ResolveArticulationBodies();
			model.OnImportCompleted();
			Assert.That(model.GetComponent<NavMeshObstacle>().carveOnlyStationary, Is.False);

			// Simulate ImportJoint dropping a fixed-joint leaf's ArticulationBody and reparenting it.
			Object.DestroyImmediate(leafLink.GetComponent<ArticulationBody>());
			leafLink.transform.SetParent(baseLink.transform, false);

			SDFormat.Import.Util.SpecifyPose(model.gameObject);

			var resolvedLeafBody = LoadPipelineTestUtil.GetField<ArticulationBody>(leafLink, "_artBody");
			Assert.That(resolvedLeafBody, Is.Not.Null);
			Assert.That(resolvedLeafBody, Is.SameAs(baseLink.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(leafLink, "_parentArtBody"), Is.SameAs(rootBody));
			Assert.That(LoadPipelineTestUtil.GetField<bool>(leafLink, "_isParentLinkModel"), Is.True);
			Assert.That(LoadPipelineTestUtil.GetField<float>(leafLink, "_totalMass"), Is.EqualTo(3f).Within(1e-5f));
			Assert.That(LoadPipelineTestUtil.GetField<float>(baseLink, "_totalMass"), Is.EqualTo(3f).Within(1e-5f));
			Assert.That(model.GetComponent<NavMeshObstacle>().carveOnlyStationary, Is.True);
		}

		private static ArticulationBody AddBranch(Transform parent, int size)
		{
			var root = new GameObject("branch").transform;
			root.SetParent(parent, false);
			var body = root.gameObject.AddComponent<ArticulationBody>();
			body.enabled = false;
			for (var i = 1; i < size; ++i)
			{
				var child = AddBranch(root, 1);
				child.jointType = ArticulationJointType.RevoluteJoint;
			}
			return body;
		}

		[TestCase(23, 0)]
		[TestCase(24, 0)]
		[TestCase(25, 2)]
		public void IslandPlan_CountsEachRootAndKeepsMatchingBranchesTogether(int trunkSize, int expected)
		{
			var trunk = AddBranch(_worldRoot.transform, trunkSize);
			var other = AddBranch(_worldRoot.transform, 30);
			var mount = new GameObject("mount").transform;
			mount.SetParent(trunk.transform, false);
			var left = AddBranch(mount, 20);
			var right = AddBranch(trunk.transform, 20);
			var independent = AddBranch(other.transform, 20);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { left, right, independent });
			Assert.That(cuts.Count, Is.EqualTo(expected));
			Assert.That(cuts, Has.No.Member(independent));
		}

		[Test]
		public void IslandPlan_MatchesFourBranchesRegardlessOfNamesAndChildOrder()
		{
			var trunk = AddBranch(_worldRoot.transform, 50);
			var mounts = new HashSet<ArticulationBody>();
			for (var i = 0; i < 4; ++i)
			{
				var mount = AddBranch(trunk.transform, 5);
				mount.name = $"mount_{i}";
				mount.transform.GetChild(i).GetComponent<ArticulationBody>().jointType =
					ArticulationJointType.PrismaticJoint;
				mounts.Add(mount);
			}
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), mounts);
			Assert.That(cuts, Is.EquivalentTo(mounts));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void IslandPlan_EqualSizesWithDifferentJointsOrBranchingAreNotSymmetric(bool changeType)
		{
			var trunk = AddBranch(_worldRoot.transform, 55);
			var a = AddBranch(trunk.transform, 5);
			var b = AddBranch(trunk.transform, 5);
			var tip = b.transform.GetChild(1);
			if (changeType)
			{
				tip.GetComponent<ArticulationBody>().jointType = ArticulationJointType.PrismaticJoint;
			}
			else
			{
				tip.SetParent(b.transform.GetChild(0), false);
			}
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { a, b });
			Assert.That(cuts.Count, Is.EqualTo(1));
			Assert.That(cuts[0] == a || cuts[0] == b, Is.True);
		}

		[Test]
		public void IslandPlan_RollsBackPartialCutsWithoutAffectingAnotherRoot()
		{
			var invalid = AddBranch(_worldRoot.transform, 65);
			var useless = AddBranch(invalid.transform, 4);
			var movable = invalid.transform.GetChild(0).GetComponent<ArticulationBody>();
			var valid = AddBranch(_worldRoot.transform, 60);
			var needed = AddBranch(valid.transform, 5);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { useless, movable, needed });
			Assert.That(cuts, Is.EqualTo(new[] { needed }));
		}

		[TestCase(127, 1)]
		[TestCase(128, 1)]
		[TestCase(129, 2)]
		public void IslandPlan_UsesOnlyNecessaryCutsAtDoubleCapacity(int total, int expected)
		{
			var trunk = AddBranch(_worldRoot.transform, total - 67);
			var large = AddBranch(trunk.transform, 64);
			var small = AddBranch(trunk.transform, 3);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { small, large });
			Assert.That(cuts.Count, Is.EqualTo(expected));
			Assert.That(cuts, Has.Member(large));
		}

		[Test]
		public void IslandPlan_SeededTreesLeaveEveryConnectedComponentWithinCapacity()
		{
			var random = new System.Random(7341);
			for (var trial = 0; trial < 24; ++trial)
			{
				var trunk = AddBranch(_worldRoot.transform, random.Next(10, 45));
				var mounts = new List<ArticulationBody> { trunk };
				var count = random.Next(6, 18);
				for (var i = 0; i < count; ++i)
				{
					var parent = mounts[random.Next(mounts.Count)];
					mounts.Add(AddBranch(parent.transform, random.Next(2, 24)));
				}

				var bodies = trunk.GetComponentsInChildren<ArticulationBody>();
				var candidates = new HashSet<ArticulationBody>(mounts.Skip(1));
				var cuts = SDFormat.Import.Util.SelectIslandSplits(bodies, candidates);
				Assert.That(cuts, Is.Unique, $"trial {trial}");
				Assert.That(cuts.All(candidates.Contains), Is.True, $"trial {trial}");
				Assert.That(cuts.Count == 0, Is.EqualTo(bodies.Length <= 64), $"trial {trial}");
				foreach (var cut in cuts)
				{
					cut.transform.SetParent(_worldRoot.transform, true);
				}
				var sizes = cuts.Append(trunk)
					.Select(root => root.GetComponentsInChildren<ArticulationBody>().Length).ToArray();
				Assert.That(sizes, Is.All.LessThanOrEqualTo(64), $"trial {trial}");
				Assert.That(sizes.Sum(), Is.EqualTo(bodies.Length), $"trial {trial}");
			}
		}

		[Test]
		public void IslandPlan_SmallestSufficientMountKeepsLargerBranchCoupled()
		{
			var trunk = AddBranch(_worldRoot.transform, 39);
			var large = AddBranch(trunk.transform, 20);
			var enough = AddBranch(trunk.transform, 8);
			var small = AddBranch(trunk.transform, 5);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { large, enough, small });
			Assert.That(cuts, Is.EqualTo(new[] { enough }));
		}

		[Test]
		public void IslandPlan_PrefersInnerMountWhenItFreesEnoughSpace()
		{
			var trunk = AddBranch(_worldRoot.transform, 50);
			var adapter = AddBranch(trunk.transform, 2);
			var hand = AddBranch(adapter.transform, 20);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { adapter, hand });
			Assert.That(cuts, Is.EqualTo(new[] { hand }));
		}

		[Test]
		public void SpecifyPose_OversizedChainWithoutFixedBoundary_DisablesOnlyThatRoot()
		{
			var oversized = AddBranch(_worldRoot.transform, 65);
			var valid = AddBranch(_worldRoot.transform, 2);
			UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new Regex("has 65 nodes.*Island disabled"));
			SDFormat.Import.Util.SpecifyPose(_worldRoot);
			Assert.That(oversized.GetComponentsInChildren<ArticulationBody>().Any(body => body.enabled), Is.False);
			Assert.That(valid.enabled, Is.True);
		}

		[Test]
		public void IslandPlan_FitsOversizedNestedMountBeforeCuttingOuterMount()
		{
			var trunk = AddBranch(_worldRoot.transform, 55);
			var arm = AddBranch(trunk.transform, 50);
			var hand = AddBranch(arm.transform, 20);
			var cuts = SDFormat.Import.Util.SelectIslandSplits(
				_worldRoot.GetComponentsInChildren<ArticulationBody>(), new() { arm, hand });
			Assert.That(cuts, Is.EqualTo(new[] { hand, arm }));
		}

		[Test]
		public void Benchmark_IterationsOverrideNestedIslandsOnlyForSelectedRobot()
		{
			var root = AddBranch(_worldRoot.transform, 1);
			var arm = AddBranch(_worldRoot.transform, 1);
			var hand = AddBranch(_worldRoot.transform, 1);
			var other = AddBranch(_worldRoot.transform, 1);
			var unrelated = AddBranch(_worldRoot.transform, 1);
			foreach (var body in new[] { root, arm, hand, other, unrelated })
				body.enabled = true;
			arm.gameObject.AddComponent<Helper.KinematicIslandFollower>()
				.Initialize(root.transform, Vector3.zero, Quaternion.identity);
			hand.gameObject.AddComponent<Helper.KinematicIslandFollower>()
				.Initialize(arm.transform, Vector3.zero, Quaternion.identity);
			unrelated.gameObject.AddComponent<Helper.KinematicIslandFollower>()
				.Initialize(other.transform, Vector3.zero, Quaternion.identity);
			var previous = (unrelated.solverIterations, unrelated.solverVelocityIterations);
			var followers = PhysicsBenchmark.CollectIslandFollowers(root.transform);
			foreach (var (position, velocity) in new[] { (2, 1), (7, 3) })
			{
				PhysicsBenchmark.SetIterations(root, followers, position, velocity);
				foreach (var body in new[] { root, arm, hand })
					Assert.That((body.solverIterations, body.solverVelocityIterations), Is.EqualTo((position, velocity)));
				Assert.That((unrelated.solverIterations, unrelated.solverVelocityIterations), Is.EqualTo(previous));
			}
		}

		[Test]
		public void Benchmark_NestedIslandsFollowParentFirstAndExcludeOtherRobots()
		{
			var model = CreateModel();
			var trunk = AddBranch(model.transform, 55);
			var arm = AddBranch(trunk.transform, 50);
			var hand = AddBranch(arm.transform, 20);
			trunk.name = "z_trunk";
			arm.name = "a_arm";
			arm.transform.localPosition = Vector3.right;
			hand.transform.localPosition = Vector3.up;
			var other = AddBranch(_worldRoot.transform, 1);
			var unrelated = AddBranch(_worldRoot.transform, 1);
			unrelated.gameObject.AddComponent<Helper.KinematicIslandFollower>()
				.Initialize(other.transform, Vector3.zero, Quaternion.identity);

			SDFormat.Import.Util.SpecifyPose(model.gameObject, islandCandidates:
				new Dictionary<ArticulationBody, Transform> { [arm] = trunk.transform, [hand] = arm.transform });
			TrackDetachedContainer(model, arm.transform);
			var followers = PhysicsBenchmark.CollectIslandFollowers(trunk.transform);
			Assert.That(followers.Select(f => f.transform), Is.EqualTo(new[] { arm.transform, hand.transform }));
			trunk.TeleportRoot(Vector3.forward, Quaternion.Euler(0, 90, 0));
			foreach (var follower in followers)
			{
				follower.Follow();
			}
			var expected = trunk.transform.TransformPoint(Vector3.right + Vector3.up);
			Assert.That(Vector3.Distance(hand.transform.position, expected), Is.LessThan(1e-5f));
		}

		[Test]
		public void SpecifyPose_AutomaticSplitPreservesWorldPoseAndFollowsAfterReset()
		{
			var model = CreateModel();
			model.name = "pose_robot";
			var parent = AddBranch(model.transform, 62);
			var mount = AddBranch(parent.transform, 3);
			parent.transform.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(0, 45, 0));
			var local = new Pose(new Vector3(0.25f, 0.5f, 0), Quaternion.Euler(15, 0, 30));
			mount.transform.SetLocalPositionAndRotation(local.position, local.rotation);
			var initial = new Pose(mount.transform.position, mount.transform.rotation);

			SDFormat.Import.Util.SpecifyPose(model.gameObject, islandCandidates:
				new Dictionary<ArticulationBody, Transform> { [mount] = parent.transform });
			TrackDetachedContainer(model, mount.transform);
			Assert.That(mount.isRoot, Is.True);
			Assert.That(Vector3.Distance(mount.transform.position, initial.position), Is.LessThan(1e-5f));
			Assert.That(Quaternion.Angle(mount.transform.rotation, initial.rotation), Is.LessThan(0.05f));
			var follower = mount.GetComponent<Helper.KinematicIslandFollower>();
			Assert.That(follower.ParentLink, Is.SameAs(parent.transform));
			model.Reset();
			parent.TeleportRoot(Vector3.left, Quaternion.Euler(0, -30, 0));
			follower.Follow();
			var expected = local.GetTransformedBy(parent.transform);
			Assert.That(Vector3.Distance(mount.transform.position, expected.position), Is.LessThan(1e-5f));
			Assert.That(Quaternion.Angle(mount.transform.rotation, expected.rotation), Is.LessThan(0.05f));
			var owned = Helper.DetachedIslandUtil.GetComponentsInChildrenIncludingOwnedDetachedIslands
				<ArticulationBody>(model.transform);
			Assert.That(owned.Length, Is.EqualTo(65));
			Assert.That(owned, Is.Unique);
		}

		// Supply assembled links without loading a scene; keep the real deferred joint and pose pipeline.
		private sealed class JointLoader : SDFormat.Import.Loader
		{
			public GameObject Root { get; set; }

			protected override IEnumerator ImportModel(SDFormat.Model model, object parentObject, Action<object> onCreatedRoot)
			{
				StoreJoints(model.Joints, Root);
				onCreatedRoot(Root);
				yield break;
			}
		}

		[Test]
		public void StartModel_AddingAnotherRobotPreservesExistingIslandLookupAndRemoval()
		{
			var owner = CreateModel();
			var hand = AddBranch(_worldRoot.transform, 2);
			Helper.DetachedIslandUtil.RegisterDetachedSubtree(owner.transform, hand.transform);
			var loader = new JointLoader { Root = new GameObject("second") };
			loader.Root.transform.SetParent(_worldRoot.transform);
			LoadPipelineTestUtil.Drive(loader.Start(new SDFormat.Model { Name = "second" }));
			var owned = Helper.DetachedIslandUtil.GetComponentsInChildrenIncludingOwnedDetachedIslands
				<ArticulationBody>(owner.transform);
			Assert.That(owned, Is.EquivalentTo(hand.GetComponentsInChildren<ArticulationBody>()));
			var removed = new List<Transform>();
			Helper.DetachedIslandUtil.TakeOwnedDetachedSubtrees(owner.transform, removed);
			Assert.That(removed, Is.EqualTo(new[] { hand.transform }));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void StartModel_JointOrderAndReloadPreserveMountMassAndTopology(bool mountFirst)
		{
			const string fixedJoint = "<joint name='mount_joint' type='fixed'>" +
				"<parent>base_link</parent><child>mount</child></joint>";
			const string tipJoint = "<joint name='tip_joint' type='revolute'>" +
				"<parent>mount</parent><child>tip</child><axis><xyz>0 0 1</xyz></axis></joint>";
			var document = new SDFormat.Root();
			document.LoadSdfString("<sdf version='1.12'><model name='ordered_robot'>" +
				"<link name='base_link'/><link name='mount'/><link name='tip'/>" +
				(mountFirst ? fixedJoint + tipJoint : tipJoint + fixedJoint) + "</model></sdf>");
			var sdf = document.StandaloneModel;

			var loader = new JointLoader();
			using var scope = new LoadPipelineTestUtil.WorldScope(_worldRoot, _worldRoot);
			foreach (var total in new[] { 65, 64 })
			{
				var model = CreateModel();
				model.name = sdf.Name;
				AddRootBody(model);
				var parent = CreateLink(model, "base_link", 2f);
				var mount = CreateLink(model, "mount", 0.75f);
				var tip = CreateLink(model, "tip", 0.25f);
				parent.tag = mount.tag = tip.tag = TagNames.Link;
				AddBranch(parent.transform, total - 4);
				loader.Root = model.gameObject;
				LoadPipelineTestUtil.Drive(loader.Start(sdf));
				Assert.That(mount.GetComponent<ArticulationBody>().mass, Is.EqualTo(0.75f));
				Assert.That(mount.JointName, Is.EqualTo("mount_joint"));
				Assert.That(tip.transform.parent, Is.SameAs(mount.transform));
				Assert.That(mount.transform.IsChildOf(parent.transform), Is.EqualTo(total == 64));
				var followers = Helper.DetachedIslandUtil.GetComponentsInChildrenIncludingOwnedDetachedIslands
					<Helper.KinematicIslandFollower>(model.transform);
				Assert.That(followers.Length, Is.EqualTo(total == 65 ? 1 : 0));
				foreach (var body in _worldRoot.GetComponentsInChildren<ArticulationBody>())
				{
					body.enabled = false;
				}
				foreach (var follower in followers)
				{
					Object.DestroyImmediate(follower.gameObject);
				}
				Object.DestroyImmediate(model.gameObject);
			}
		}

		private void TrackDetachedContainer(Helper.Model model, Transform child)
		{
			if (!child.IsChildOf(_worldRoot.transform))
			{
				var detachedContainer = Main.WorldRoot != null
					? Main.WorldRoot.transform.Find($"{model.name}_DetachedIslands")?.gameObject
					: child.root.gameObject;
				if (detachedContainer != null)
				{
					_created.Add(detachedContainer);
				}
			}
		}

		[Test]
		public void SpecifyPose_SplitOffIslandLinks_HaveArticulationBodiesResolved()
		{
			var model = CreateModel();
			model.name = "split_robot";
			var armLink = CreateLink(model, "arm_link", 2f);
			var handBase = CreateLink(model, "hand_base", 1.5f);
			var fingerLink = CreateLink(model, "finger_link", 0.5f);
			armLink.tag = TagNames.Link;
			handBase.tag = TagNames.Link;
			fingerLink.tag = TagNames.Link;
			AddRootBody(model, 1f);

			handBase.transform.SetParent(armLink.transform, false);
			fingerLink.transform.SetParent(handBase.transform, false);

			armLink.ResolveArticulationBodies();
			handBase.ResolveArticulationBodies();
			fingerLink.ResolveArticulationBodies();
			Assert.That(LoadPipelineTestUtil.GetField<Helper.Link>(handBase, "_parentLink"), Is.SameAs(armLink));
			Assert.That(LoadPipelineTestUtil.GetField<bool>(handBase, "_isParentLinkModel"), Is.True);

			var pendingSplits = new List<(Transform parentLink, Transform childRoot, string rootModelName)>
			{
				(armLink.transform, handBase.transform, model.name)
			};

			SDFormat.Import.Util.SpecifyPose(model.gameObject, pendingSplits);

			TrackDetachedContainer(model, handBase.transform);

			Assert.That(handBase.transform.IsChildOf(armLink.transform), Is.False);
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(handBase, "_artBody"), Is.SameAs(handBase.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(handBase, "_parentArtBody"), Is.Null);
			Assert.That(LoadPipelineTestUtil.GetField<Helper.Link>(handBase, "_parentLink"), Is.Null);
			Assert.That(LoadPipelineTestUtil.GetField<bool>(handBase, "_isParentLinkModel"), Is.False);

			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(fingerLink, "_artBody"), Is.SameAs(fingerLink.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<ArticulationBody>(fingerLink, "_parentArtBody"), Is.SameAs(handBase.GetComponent<ArticulationBody>()));
			Assert.That(LoadPipelineTestUtil.GetField<Helper.Link>(fingerLink, "_parentLink"), Is.SameAs(handBase));
			Assert.That(LoadPipelineTestUtil.GetField<bool>(fingerLink, "_isParentLinkModel"), Is.True);
		}
	}

	public class ImportBaseDiagnosticsTests
	{
		private sealed class StubImporter : SDFormat.Import.Base
		{
			private readonly Action<SDFormat.Model> _onImportModel;

			public StubImporter(Action<SDFormat.Model> onImportModel = null)
			{
				_onImportModel = onImportModel;
			}

			protected override IEnumerator ImportModel(SDFormat.Model model, object parentObject, Action<object> onCreatedRoot)
			{
				_onImportModel?.Invoke(model);
				yield break;
			}
		}

		private static void StepCoroutine(IEnumerator routine)
		{
			while (routine.MoveNext())
			{
				if (routine.Current is IEnumerator nested)
				{
					StepCoroutine(nested);
				}
			}
		}

		private static IEnumerator BusyRoutine(int sleepMs)
		{
			Thread.Sleep(sleepMs);
			yield return null;
		}

		private static double MaxNumericValue(string text)
		{
			var max = 0.0;
			foreach (Match match in Regex.Matches(text, @"\d+(?:\.\d+)?"))
			{
				if (double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > max)
				{
					max = value;
				}
			}
			return max;
		}

		private static string ExtractDiagSegment(string logLine)
		{
			var separator = logLine.IndexOf(" | ", StringComparison.Ordinal);
			Assert.That(separator, Is.GreaterThanOrEqualTo(0), $"Missing diag separator in log: {logLine}");
			return logLine.Substring(separator + 3);
		}

		[SetUp]
		public void SetUp()
		{
			LoadFrameBudget.TakeDiagReport();
		}

		[TearDown]
		public void TearDown()
		{
			LoadFrameBudget.TakeDiagReport();
		}

		[Test]
		public void StartWorld_FlushesDiagnosticsAndLogsLoadTime_WithoutLeakingIntoSubsequentModel()
		{
			var emptyReport = LoadFrameBudget.TakeDiagReport();

			// Seed stale diagnostics before Start(World) to verify both pre-start reset and finally flush.
			LoadPipelineTestUtil.Drive(BusyRoutine(50));
			var staleReport = LoadFrameBudget.TakeDiagReport();
			Assert.That(MaxNumericValue(staleReport), Is.GreaterThanOrEqualTo(40.0),
				$"Precondition: expected >= 40ms in LoadFrameBudget report, got '{staleReport}'.");

			LoadPipelineTestUtil.Drive(BusyRoutine(50));

			var logs = new List<string>();
			void OnLog(string condition, string stackTrace, LogType type) => logs.Add(condition);
			Application.logMessageReceived += OnLog;
			try
			{
				var importer = new StubImporter();
				StepCoroutine(importer.Start(new SDFormat.World { Name = "diag_world" }));

				Assert.That(LoadFrameBudget.TakeDiagReport(), Is.EqualTo(emptyReport),
					"Start(World) must flush LoadFrameBudget diagnostics in finally.");

				StepCoroutine(importer.Start(new SDFormat.Model { Name = "diag_model" }));

				Assert.That(LoadFrameBudget.TakeDiagReport(), Is.EqualTo(emptyReport),
					"Start(Model) must flush LoadFrameBudget diagnostics in finally.");
			}
			finally
			{
				Application.logMessageReceived -= OnLog;
			}

			var worldLog = logs.FirstOrDefault(m => m.Contains("[LoadTime] world 'diag_world':"));
			var modelLog = logs.FirstOrDefault(m => m.Contains("[LoadTime] model 'diag_model':"));
			Assert.That(worldLog, Is.Not.Null, "Start(World) should log a [LoadTime] world summary.");
			Assert.That(modelLog, Is.Not.Null, "Start(Model) should log a [LoadTime] model summary.");

			Assert.That(MaxNumericValue(ExtractDiagSegment(worldLog)), Is.LessThan(25.0),
				$"Start(World) should clear pre-existing stale counters before running: {worldLog}");
			Assert.That(MaxNumericValue(ExtractDiagSegment(modelLog)), Is.LessThan(25.0),
				$"Start(Model) should not inherit world counters: {modelLog}");
		}

		[Test]
		public void StartModel_DiscardsStaleDiagnosticsBeforeRunning_AndRecordsOwnWork()
		{
			var emptyReport = LoadFrameBudget.TakeDiagReport();

			// Leave 50ms of stale diagnostics in LoadFrameBudget before Start(Model).
			LoadPipelineTestUtil.Drive(BusyRoutine(50));

			var logs = new List<string>();
			void OnLog(string condition, string stackTrace, LogType type) => logs.Add(condition);
			Application.logMessageReceived += OnLog;
			try
			{
				var fastImporter = new StubImporter();
				StepCoroutine(fastImporter.Start(new SDFormat.Model { Name = "fast_model" }));

				var slowImporter = new StubImporter(_ => Thread.Sleep(50));
				StepCoroutine(slowImporter.Start(new SDFormat.Model { Name = "slow_model" }));
			}
			finally
			{
				Application.logMessageReceived -= OnLog;
			}

			var fastLog = logs.FirstOrDefault(m => m.Contains("[LoadTime] model 'fast_model':"));
			var slowLog = logs.FirstOrDefault(m => m.Contains("[LoadTime] model 'slow_model':"));
			Assert.That(fastLog, Is.Not.Null);
			Assert.That(slowLog, Is.Not.Null);

			Assert.That(MaxNumericValue(ExtractDiagSegment(fastLog)), Is.LessThan(25.0),
				$"Stale diagnostics leaked into fast_model: {fastLog}");
			Assert.That(MaxNumericValue(ExtractDiagSegment(slowLog)), Is.GreaterThanOrEqualTo(40.0),
				$"slow_model's own work should be reflected in diagnostics: {slowLog}");
			Assert.That(LoadFrameBudget.TakeDiagReport(), Is.EqualTo(emptyReport));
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
		public void PhysX5_DecomposedMeshPreservesGapAfterScalingAndTranslation()
		{
			if (!Lge.PhysicsBackend.PhysX5.PhysicsBackendInfo.IsActive)
			{
				Assert.Ignore("PhysX 5 is not the active backend.");
			}
			UseStrictDecomposition();
			var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
			try
			{
				var filter = CreateMeshObject(LoadPipelineTestUtil.CreateDumbbell());
				UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(filter.gameObject, scene);
				filter.transform.position = new Vector3(10, 2, -5);
				filter.transform.localScale = new Vector3(0.5f, 2, 1);
				var colliders = Apply(filter);
				_created.AddRange(colliders.Select(c => c.sharedMesh));
				Assert.That(colliders.Length, Is.GreaterThanOrEqualTo(2));
				var body = filter.gameObject.AddComponent<Rigidbody>();
				body.isKinematic = true;
				Physics.SyncTransforms();
				var physics = scene.GetPhysicsScene();
				physics.Simulate(0.01f);
				var center = filter.transform.position + Vector3.up * 3;
				Assert.That(physics.Raycast(center, Vector3.down, 6f), Is.False, "The gap must remain open.");
				foreach (var offset in new[] { -1.5f, 1.5f })
				{
					Assert.That(physics.Raycast(center + Vector3.right * offset, Vector3.down, out var hit, 6f), Is.True);
					Assert.That(hit.collider.attachedRigidbody, Is.SameAs(body));
					Assert.That(hit.distance, Is.EqualTo(2f).Within(0.05f));
				}
			}
			finally
			{
				UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
			}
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

		[TestCase(false)]
		[TestCase(true)]
		public void Decomposition_ReloadsOrRebuildsDiskCache(bool truncate)
		{
			UseStrictDecomposition();
			_cacheDirectory = Path.Combine(Path.GetTempPath(), "cloisim-vhacd-test-" + Guid.NewGuid().ToString("N"));
			var cache = new VhacdCache(_cacheDirectory);
			VHACD.SetDiskCache(cache);

			var mesh = LoadPipelineTestUtil.CreateDumbbell();
			var original = Apply(CreateMeshObject(mesh));
			_created.AddRange(original.Select(collider => collider.sharedMesh));
			var file = Directory.GetFiles(_cacheDirectory, "*.bin", SearchOption.AllDirectories).Single();
			if (truncate)
			{
				using var stream = File.OpenWrite(file);
				stream.SetLength(stream.Length / 2);
			}

			VHACD.ClearCache();
			var reloaded = Apply(CreateMeshObject(LoadPipelineTestUtil.CreateDumbbell()));
			_created.AddRange(reloaded.Select(collider => collider.sharedMesh));

			Assert.That(reloaded.Length, Is.EqualTo(original.Length));
			Assert.That(reloaded.All(item => item.convex), Is.True);
			var key = VhacdCache.ComputeKey(mesh.vertices, mesh.triangles, VHACD.Params);
			Assert.That(cache.TryLoad(key, out var hulls), Is.True);
			Assert.That(hulls.Length, Is.EqualTo(original.Length));
		}
	}
}

/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using SDFormat.Implement;
using UnityEngine;

namespace CLOiSim.Tests.EditMode
{
	/// <summary>
	/// SDF primitive geometry (box, sphere, cylinder, ellipsoid, cone, capsule):
	/// SDF -> Unity axis mapping, outward face winding, native colliders and the procedural mesh cache.
	/// </summary>
	public class GeometryPrimitiveEditModeTests
	{
		private const float Tolerance = 1e-4f;

		private readonly List<Object> _created = new();

		[TearDown]
		public void TearDown()
		{
			foreach (var obj in _created)
			{
				if (obj != null)
				{
					Object.DestroyImmediate(obj);
				}
			}
			_created.Clear();
		}

		private T Track<T>(T obj) where T : Object
		{
			_created.Add(obj);
			return obj;
		}

		private static void AssertVector(Vector3 actual, Vector3 expected, float tolerance, string message)
		{
			Assert.That(Vector3.Distance(actual, expected), Is.LessThan(tolerance), $"{message}: expected {expected:F4}, got {actual:F4}");
		}

		private static SDFormat.Geometry MakeGeometry(SDFormat.GeometryType type)
		{
			var geometry = new SDFormat.Geometry { Type = type };
			switch (type)
			{
				case SDFormat.GeometryType.Box:
					geometry.BoxShape = new SDFormat.Box { Size = new SDFormat.Math.Vector3d(1, 2, 3) };
					break;
				case SDFormat.GeometryType.Sphere:
					geometry.SphereShape = new SDFormat.Sphere { Radius = 0.3 };
					break;
				case SDFormat.GeometryType.Cylinder:
					geometry.CylinderShape = new SDFormat.Cylinder { Radius = 0.2, Length = 0.8 };
					break;
				case SDFormat.GeometryType.Ellipsoid:
					geometry.EllipsoidShape = new SDFormat.Ellipsoid { Radii = new SDFormat.Math.Vector3d(0.1, 0.2, 0.3) };
					break;
				case SDFormat.GeometryType.Cone:
					geometry.ConeShape = new SDFormat.Cone { Radius = 0.3, Length = 0.6 };
					break;
				case SDFormat.GeometryType.Capsule:
					geometry.CapsuleShape = new SDFormat.Capsule { Radius = 0.1, Length = 0.4 };
					break;
			}
			return geometry;
		}

		private Mesh MakeVisualMesh(SDFormat.Geometry geometry)
		{
			var visual = Track(new GameObject("visual") { tag = TagNames.Visual });
			visual.GenerateMesh(geometry);

			var meshFilter = visual.GetComponentInChildren<MeshFilter>();
			Assert.That(meshFilter, Is.Not.Null, $"{geometry.Type}: no mesh generated");
			Assert.That(meshFilter.sharedMesh, Is.Not.Null);
			return Track(meshFilter.sharedMesh);
		}

		private GameObject MakeEnhancedCollider(SDFormat.Geometry geometry, out bool enhanced)
		{
			var target = Track(new GameObject("collision"));

			var method = typeof(SDFormat.Import.Loader).GetMethod(
				"EnhanceCollisionPerformance", BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.That(method, Is.Not.Null, "Loader.EnhanceCollisionPerformance() not found");

			enhanced = (bool)method.Invoke(new SDFormat.Import.Loader(), new object[] { geometry, target });
			return target;
		}

		#region Visual mesh

		[Test]
		public void Box_SizeMapsSdfAxesToUnity()
		{
			var size = MakeVisualMesh(MakeGeometry(SDFormat.GeometryType.Box)).bounds.size;

			// SDF (x 1, y 2, z 3) -> Unity (x = SDF y, y = SDF z, z = SDF x)
			AssertVector(size, new Vector3(2f, 3f, 1f), Tolerance, "box size");
		}

		[Test]
		public void Sphere_DiameterMatchesRadius()
		{
			var bounds = MakeVisualMesh(MakeGeometry(SDFormat.GeometryType.Sphere)).bounds;

			AssertVector(bounds.center, Vector3.zero, 0.01f, "sphere center");
			Assert.That(bounds.size.x, Is.EqualTo(0.6f).Within(0.012f));
			Assert.That(bounds.size.y, Is.EqualTo(0.6f).Within(0.012f));
			Assert.That(bounds.size.z, Is.EqualTo(0.6f).Within(0.012f));
		}

		[Test]
		public void Cylinder_CollisionCookingPreservesWheelDimensions()
		{
			if (!Lge.PhysicsBackend.PhysX5.PhysicsBackendInfo.IsActive)
				Assert.Ignore("PhysX 5 is not active.");

			var collision = Track(new GameObject("wheel") { tag = TagNames.Collision });
			var geometry = MakeGeometry(SDFormat.GeometryType.Cylinder);
			geometry.CylinderShape = new SDFormat.Cylinder { Radius = 0.085, Length = 0.064 };
			collision.GenerateMesh(geometry);
			var filter = collision.GetComponentInChildren<MeshFilter>();
			var mesh = Track(filter.sharedMesh);
			Assert.That(mesh.bounds.extents.x, Is.EqualTo(1f).Within(Tolerance));
			AssertVector(Vector3.Scale(mesh.bounds.size, filter.transform.lossyScale),
				new Vector3(0.17f, 0.064f, 0.17f), Tolerance, "scaled wheel size");
		}

		[Test]
		public void Cylinder_LengthRunsAlongSdfZ()
		{
			var bounds = MakeVisualMesh(MakeGeometry(SDFormat.GeometryType.Cylinder)).bounds;

			AssertVector(bounds.center, Vector3.zero, Tolerance, "cylinder center");
			AssertVector(bounds.size, new Vector3(0.4f, 0.8f, 0.4f), Tolerance, "cylinder size");
		}

		[Test]
		public void Ellipsoid_RadiiMapSdfAxesToUnity()
		{
			var size = MakeVisualMesh(MakeGeometry(SDFormat.GeometryType.Ellipsoid)).bounds.size;

			// SDF radii (x 0.1, y 0.2, z 0.3) -> Unity diameters (x 0.4, y 0.6, z 0.2)
			Assert.That(size.x, Is.EqualTo(0.4f).Within(0.008f), "Unity x = SDF y");
			Assert.That(size.y, Is.EqualTo(0.6f).Within(0.012f), "Unity y = SDF z");
			Assert.That(size.z, Is.EqualTo(0.2f).Within(0.004f), "Unity z = SDF x");
		}

		[Test]
		public void Cone_ApexPointsAlongSdfZ_AndIsCentered()
		{
			var mesh = MakeVisualMesh(MakeGeometry(SDFormat.GeometryType.Cone));

			AssertVector(mesh.bounds.center, Vector3.zero, Tolerance, "cone center");
			AssertVector(mesh.bounds.size, new Vector3(0.6f, 0.6f, 0.6f), Tolerance, "cone size");

			foreach (var vertex in mesh.vertices)
			{
				var radial = new Vector2(vertex.x, vertex.z).magnitude;
				if (vertex.y > 0.3f - Tolerance)
				{
					Assert.That(radial, Is.LessThan(Tolerance), "apex must be at +SDF z");
				}
				else
				{
					Assert.That(vertex.y, Is.EqualTo(-0.3f).Within(Tolerance), "base must be at -length/2");
				}
			}
		}

		[TestCase(SDFormat.GeometryType.Box)]
		[TestCase(SDFormat.GeometryType.Sphere)]
		[TestCase(SDFormat.GeometryType.Cylinder)]
		[TestCase(SDFormat.GeometryType.Ellipsoid)]
		[TestCase(SDFormat.GeometryType.Cone)]
		[TestCase(SDFormat.GeometryType.Capsule)]
		public void Primitive_FacesPointOutward(SDFormat.GeometryType type)
		{
			var mesh = MakeVisualMesh(MakeGeometry(type));
			var center = mesh.bounds.center;
			var vertices = mesh.vertices;
			var triangles = mesh.triangles;

			var inward = 0;
			var faces = 0;
			for (var i = 0; i < triangles.Length; i += 3)
			{
				var a = vertices[triangles[i]];
				var b = vertices[triangles[i + 1]];
				var c = vertices[triangles[i + 2]];

				// Unity front faces are clockwise: Cross(b - a, c - a) is the front normal
				var normal = Vector3.Cross(b - a, c - a);
				if (normal.sqrMagnitude < 1e-12f)
				{
					continue;
				}

				faces++;
				if (Vector3.Dot(normal, (a + b + c) / 3f - center) < 0f)
				{
					inward++;
				}
			}

			Assert.That(faces, Is.GreaterThan(0));
			Assert.That(inward, Is.Zero, $"{type}: {inward}/{faces} faces point inward (culled from outside)");
		}

		#endregion

		#region Native colliders

		[Test]
		public void BoxCollider_SizeMapsSdfAxesToUnity()
		{
			var target = MakeEnhancedCollider(MakeGeometry(SDFormat.GeometryType.Box), out var enhanced);

			Assert.That(enhanced, Is.True);
			var collider = target.GetComponent<BoxCollider>();
			Assert.That(collider, Is.Not.Null);
			AssertVector(collider.size, new Vector3(2f, 3f, 1f), Tolerance, "box collider size");
			AssertVector(collider.center, Vector3.zero, Tolerance, "box collider center");
		}

		[Test]
		public void SphereCollider_RadiusMatches()
		{
			var target = MakeEnhancedCollider(MakeGeometry(SDFormat.GeometryType.Sphere), out var enhanced);

			Assert.That(enhanced, Is.True);
			var collider = target.GetComponent<SphereCollider>();
			Assert.That(collider, Is.Not.Null);
			Assert.That(collider.radius, Is.EqualTo(0.3f).Within(Tolerance));
		}

		[Test]
		public void BoxCollider_MatchesVisualMeshExtent()
		{
			var geometry = MakeGeometry(SDFormat.GeometryType.Box);
			var visualSize = MakeVisualMesh(geometry).bounds.size;
			var collider = MakeEnhancedCollider(geometry, out _).GetComponent<BoxCollider>();

			AssertVector(collider.size, visualSize, Tolerance, "collider vs visual");
		}

		[TestCase(SDFormat.GeometryType.Cylinder)]
		[TestCase(SDFormat.GeometryType.Ellipsoid)]
		[TestCase(SDFormat.GeometryType.Cone)]
		public void NonNativeShapes_FallBackToMeshCollider(SDFormat.GeometryType type)
		{
			var target = MakeEnhancedCollider(MakeGeometry(type), out var enhanced);

			Assert.That(enhanced, Is.False);
			Assert.That(target.GetComponent<Collider>(), Is.Null);
		}

		#endregion

		#region Procedural mesh cache

		[Test]
		public void MeshCache_DestroyedEntry_IsRebuilt()
		{
			var cacheField = typeof(ProceduralMesh).GetField("MeshObjectCache", BindingFlags.NonPublic | BindingFlags.Static);
			Assert.That(cacheField, Is.Not.Null, "ProceduralMesh.MeshObjectCache not found");
			var cache = (Dictionary<int, Mesh>)cacheField.GetValue(null);

			Track(ProceduralMesh.CreateBox());
			var key = (int)ProceduralMesh.Type.BOX;
			Assert.That(cache.ContainsKey(key), Is.True);

			// e.g. unused-asset cleanup after leaving play mode
			Object.DestroyImmediate(cache[key]);

			var mesh = Track(ProceduralMesh.CreateBox(1f, 2f, 3f));
			Assert.That(mesh, Is.Not.Null);
			Assert.That(mesh.vertexCount, Is.GreaterThan(0));
			Assert.That(cache[key] != null, Is.True, "cache entry must be rebuilt");
		}

		#endregion
	}
}

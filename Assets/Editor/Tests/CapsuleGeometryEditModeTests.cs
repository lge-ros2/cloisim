/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Reflection;
using NUnit.Framework;
using SDFormat.Implement;
using UnityEngine;

namespace CLOiSim.Tests.EditMode
{
	public class CapsuleGeometryEditModeTests
	{
		private const float Tolerance = 1e-5f;

		private GameObject _root;

		[TearDown]
		public void TearDown()
		{
			if (_root != null)
			{
				Object.DestroyImmediate(_root);
			}
		}

		private static SDFormat.Geometry MakeCapsule(double radius, double length)
		{
			return new SDFormat.Geometry
			{
				Type = SDFormat.GeometryType.Capsule,
				CapsuleShape = new SDFormat.Capsule { Radius = radius, Length = length }
			};
		}

		private CapsuleCollider MakeCollider(SDFormat.Geometry geometry)
		{
			_root = new GameObject("CapsuleCollision");

			var method = typeof(SDFormat.Import.Loader).GetMethod(
				"EnhanceCollisionPerformance", BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.That(method, Is.Not.Null, "Loader.EnhanceCollisionPerformance() not found");

			var enhanced = (bool)method.Invoke(new SDFormat.Import.Loader(), new object[] { geometry, _root });
			Assert.That(enhanced, Is.True);

			var collider = _root.GetComponent<CapsuleCollider>();
			Assert.That(collider, Is.Not.Null);
			return collider;
		}

		private Bounds MakeVisualMeshBounds(SDFormat.Geometry geometry)
		{
			_root = new GameObject("CapsuleVisual") { tag = TagNames.Visual };
			_root.GenerateMesh(geometry);

			var meshFilter = _root.GetComponentInChildren<MeshFilter>();
			Assert.That(meshFilter, Is.Not.Null);
			Assert.That(meshFilter.sharedMesh, Is.Not.Null);
			return meshFilter.sharedMesh.bounds;
		}

		[Test]
		public void CapsuleCollider_HeightIncludesBothHemispheres()
		{
			var collider = MakeCollider(MakeCapsule(0.01, 0.186));

			Assert.That(collider.radius, Is.EqualTo(0.01f).Within(Tolerance));
			Assert.That(collider.height, Is.EqualTo(0.206f).Within(Tolerance));
			Assert.That(collider.direction, Is.EqualTo(1), "SDF z maps to Unity y");
		}

		[Test]
		public void CapsuleVisualMesh_HeightIncludesBothHemispheres()
		{
			var size = MakeVisualMeshBounds(MakeCapsule(0.01, 0.186)).size;

			Assert.That(size.y, Is.EqualTo(0.206f).Within(Tolerance));
			Assert.That(size.x, Is.EqualTo(0.02f).Within(Tolerance));
			Assert.That(size.z, Is.EqualTo(0.02f).Within(Tolerance));
		}

		[Test]
		public void Capsule_ZeroLength_IsSphere()
		{
			const float radius = 0.05f;

			var collider = MakeCollider(MakeCapsule(radius, 0));
			Assert.That(collider.height, Is.EqualTo(2f * radius).Within(Tolerance));
			Object.DestroyImmediate(_root);

			var size = MakeVisualMeshBounds(MakeCapsule(radius, 0)).size;
			Assert.That(size.y, Is.EqualTo(2f * radius).Within(Tolerance));
		}
	}
}

/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using SDFormat.Implement;
using UnityEngine;

namespace CLOiSim.Tests.EditMode
{
	/// <summary>
	/// SDF geometry semantics vs. the Gazebo reference implementation
	/// (polyline extrusion, plane normal, heightmap placement/orientation, submesh center).
	/// </summary>
	public class GeometryConformanceEditModeTests
	{
		private const float Tolerance = 1e-4f;

		private readonly List<Object> _created = new();
		private readonly List<string> _tempFiles = new();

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

			foreach (var path in _tempFiles)
			{
				File.Delete(path);
			}
			_tempFiles.Clear();
		}

		private T Track<T>(T obj) where T : Object
		{
			_created.Add(obj);
			return obj;
		}

		private string TempFile(string extension)
		{
			var path = Path.Combine(Path.GetTempPath(), $"cloisim_geom_{System.Guid.NewGuid():N}{extension}");
			_tempFiles.Add(path);
			return path;
		}

		private static void AssertVector(Vector3 actual, Vector3 expected, string message)
		{
			Assert.That(Vector3.Distance(actual, expected), Is.LessThan(Tolerance), $"{message}: expected {expected:F4}, got {actual:F4}");
		}

		// Face normals following Unity's clockwise front-face winding.
		private static IEnumerable<(Vector3 center, Vector3 normal)> FaceNormals(Mesh mesh)
		{
			var vertices = mesh.vertices;
			var triangles = mesh.triangles;
			for (var i = 0; i < triangles.Length; i += 3)
			{
				var a = vertices[triangles[i]];
				var b = vertices[triangles[i + 1]];
				var c = vertices[triangles[i + 2]];
				var normal = Vector3.Cross(b - a, c - a);
				if (normal.sqrMagnitude > 1e-12f)
				{
					yield return ((a + b + c) / 3f, normal.normalized);
				}
			}
		}

		#region Polyline

		private static SDFormat.Polyline MakeLShape()
		{
			var polyline = new SDFormat.Polyline { Height = 0.3 };
			polyline.Points.Add(new SDFormat.Math.Vector2d(0, 0));
			polyline.Points.Add(new SDFormat.Math.Vector2d(1.0, 0));
			polyline.Points.Add(new SDFormat.Math.Vector2d(1.0, 0.2));
			polyline.Points.Add(new SDFormat.Math.Vector2d(0.2, 0.2));
			polyline.Points.Add(new SDFormat.Math.Vector2d(0.2, 0.6));
			polyline.Points.Add(new SDFormat.Math.Vector2d(0, 0.6));
			return polyline;
		}

		[Test]
		public void Polyline_LiesInSdfXyPlane_AndExtrudesUpFromZero()
		{
			var mesh = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { MakeLShape() }));
			Assert.That(mesh, Is.Not.Null);

			// SDF x [0, 1] -> Unity z, SDF y [0, 0.6] -> Unity -x, SDF z [0, 0.3] -> Unity y
			var bounds = mesh.bounds;
			AssertVector(bounds.min, new Vector3(-0.6f, 0f, 0f), "bounds.min");
			AssertVector(bounds.max, new Vector3(0f, 0.3f, 1.0f), "bounds.max");

			// The inner corner (SDF 0.2, 0.2) must exist on the top face; a mirrored shape would not have it.
			var innerCorner = SDF2Unity.Position(0.2, 0.2, 0.3);
			Assert.That(mesh.vertices, Has.Some.Matches<Vector3>(v => Vector3.Distance(v, innerCorner) < Tolerance),
				"inner corner of the L shape not found");
		}

		[Test]
		public void Polyline_CapFacesPointOutward()
		{
			var mesh = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { MakeLShape() }));

			var topFaces = 0;
			var bottomFaces = 0;
			foreach (var (center, normal) in FaceNormals(mesh))
			{
				if (Mathf.Abs(normal.y) < 0.99f)
				{
					continue;
				}

				if (center.y > 0.3f - Tolerance)
				{
					Assert.That(normal.y, Is.GreaterThan(0f), "top cap face points down");
					topFaces++;
				}
				else if (center.y < Tolerance)
				{
					Assert.That(normal.y, Is.LessThan(0f), "bottom cap face points up");
					bottomFaces++;
				}
			}

			Assert.That(topFaces, Is.GreaterThan(0));
			Assert.That(bottomFaces, Is.GreaterThan(0));
		}

		private static SDFormat.Polyline MakeLoop(double height, params (double x, double y)[] points)
		{
			var polyline = new SDFormat.Polyline { Height = height };
			foreach (var (x, y) in points)
			{
				polyline.Points.Add(new SDFormat.Math.Vector2d(x, y));
			}
			return polyline;
		}

		// Area of the cap faces at the given Unity y, by facing direction.
		private static float CapArea(Mesh mesh, float y, bool facingUp)
		{
			var vertices = mesh.vertices;
			var triangles = mesh.triangles;
			var area = 0f;
			for (var i = 0; i < triangles.Length; i += 3)
			{
				var a = vertices[triangles[i]];
				var b = vertices[triangles[i + 1]];
				var c = vertices[triangles[i + 2]];
				var cross = Vector3.Cross(b - a, c - a);
				if (cross.sqrMagnitude < 1e-12f || Mathf.Abs(cross.normalized.y) < 0.99f)
				{
					continue;
				}

				if (Mathf.Abs((a.y + b.y + c.y) / 3f - y) < Tolerance && (cross.y > 0f) == facingUp)
				{
					area += cross.magnitude * 0.5f;
				}
			}
			return area;
		}

		[Test]
		public void Polyline_CapArea_MatchesPolygonArea()
		{
			var mesh = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { MakeLShape() }));

			// L shape: 1.0 x 0.2 + 0.2 x 0.4
			Assert.That(CapArea(mesh, 0.3f, true), Is.EqualTo(0.28f).Within(Tolerance), "top cap");
			Assert.That(CapArea(mesh, 0f, false), Is.EqualTo(0.28f).Within(Tolerance), "bottom cap");
		}

		[Test]
		public void Polyline_OpenAndClosedLoops_ProduceSameShape()
		{
			var points = new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 0.2), (0.2, 0.2), (0.2, 0.6), (0.0, 0.6) };
			var closedPoints = new List<(double, double)>(points) { points[0] };

			var open = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { MakeLoop(0.3, points) }));
			var closed = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { MakeLoop(0.3, closedPoints.ToArray()) }));

			AssertVector(open.bounds.min, closed.bounds.min, "bounds.min");
			AssertVector(open.bounds.max, closed.bounds.max, "bounds.max");
			Assert.That(CapArea(open, 0.3f, true), Is.EqualTo(CapArea(closed, 0.3f, true)).Within(Tolerance));
		}

		[Test]
		public void Polyline_SecondLoop_IsHole()
		{
			var outer = MakeLoop(0.2, (0, 0), (1, 0), (1, 1), (0, 1), (0, 0));
			var inner = MakeLoop(0.2, (0.3, 0.3), (0.7, 0.3), (0.7, 0.7), (0.3, 0.7), (0.3, 0.3));
			var mesh = Track(ProceduralMesh.CreatePolylines(new List<SDFormat.Polyline> { outer, inner }));

			AssertVector(mesh.bounds.min, new Vector3(-1f, 0f, 0f), "bounds.min");
			AssertVector(mesh.bounds.max, new Vector3(0f, 0.2f, 1f), "bounds.max");

			// 1 x 1 frame minus the 0.4 x 0.4 hole
			Assert.That(CapArea(mesh, 0.2f, true), Is.EqualTo(0.84f).Within(Tolerance), "top cap must leave the hole open");
			Assert.That(CapArea(mesh, 0f, false), Is.EqualTo(0.84f).Within(Tolerance), "bottom cap must leave the hole open");

			// the hole has walls at its edges
			var holeWall = SDF2Unity.Position(0.3, 0.5, 0.1);
			Assert.That(mesh.vertices, Has.Some.Matches<Vector3>(v =>
				Mathf.Abs(v.z - holeWall.z) < Tolerance && v.y > 0.2f - Tolerance), "inner wall missing");
		}

		#endregion

		#region Plane

		[Test]
		public void Plane_DefaultNormal_IsHorizontalFacingUp()
		{
			var mesh = Track(ProceduralMesh.CreatePlane(1f, 1f, Vector3.up));

			Assert.That(mesh.bounds.size.y, Is.LessThan(Tolerance));
			foreach (var (_, normal) in FaceNormals(mesh))
			{
				Assert.That(normal.y, Is.GreaterThan(0.99f));
			}
		}

		[Test]
		public void Plane_SdfNormalX_IsVerticalWallFacingSdfX()
		{
			// SDF normal (1, 0, 0) -> Unity +z
			var normal = SDF2Unity.Position(1, 0, 0);
			var mesh = Track(ProceduralMesh.CreatePlane(1f, 1f, normal));

			Assert.That(mesh.bounds.size.z, Is.LessThan(Tolerance), "plane is not perpendicular to its normal");
			Assert.That(mesh.bounds.size.x, Is.EqualTo(1f).Within(Tolerance));
			Assert.That(mesh.bounds.size.y, Is.EqualTo(1f).Within(Tolerance));
			foreach (var (_, faceNormal) in FaceNormals(mesh))
			{
				Assert.That(Vector3.Dot(faceNormal, normal), Is.GreaterThan(0.99f));
			}
		}

		[Test]
		public void Plane_NonSquareResolution_HasValidTriangles()
		{
			var mesh = Track(ProceduralMesh.CreatePlane(1f, 1f, Vector3.up, 4, 2));

			var used = new HashSet<int>(mesh.triangles);
			Assert.That(used.Count, Is.EqualTo(mesh.vertexCount), "every grid vertex must belong to a face");
			Assert.That(mesh.triangles.Length, Is.EqualTo(4 * 2 * 6));
		}

		[Test]
		public void Plane_SizeMapsSdfXToUnityZ()
		{
			var geometry = new SDFormat.Geometry
			{
				Type = SDFormat.GeometryType.Plane,
				PlaneShape = new SDFormat.Plane { Size = new SDFormat.Math.Vector2d(2, 1) }
			};

			var visual = Track(new GameObject("visual") { tag = TagNames.Visual });
			visual.GenerateMesh(geometry);
			var mesh = Track(visual.GetComponentInChildren<MeshFilter>().sharedMesh);

			// SDF size (x 2, y 1) -> Unity z 2, Unity x 1
			AssertVector(mesh.bounds.size, new Vector3(1f, 0f, 2f), "plane size");
			AssertVector(mesh.bounds.center, Vector3.zero, "plane center");
		}

		[Test]
		public void Plane_TiltedNormal_IsPerpendicularAndFacesNormal()
		{
			var normal = SDF2Unity.Position(0, -0.7071068, 0.7071068).normalized;
			var mesh = Track(ProceduralMesh.CreatePlane(1f, 1f, normal));

			foreach (var vertex in mesh.vertices)
			{
				Assert.That(Vector3.Dot(vertex, normal), Is.EqualTo(0f).Within(Tolerance), "vertex off the plane");
			}

			var maxRadius = 0f;
			foreach (var vertex in mesh.vertices)
			{
				maxRadius = Mathf.Max(maxRadius, vertex.magnitude);
			}
			Assert.That(maxRadius, Is.EqualTo(Mathf.Sqrt(0.5f)).Within(Tolerance), "tilting must not change the plane size");

			foreach (var (_, faceNormal) in FaceNormals(mesh))
			{
				Assert.That(Vector3.Dot(faceNormal, normal), Is.GreaterThan(0.99f));
			}
		}

		[Test]
		public void Plane_TiltedCall_DoesNotMutateCachedGrid()
		{
			Track(ProceduralMesh.CreatePlane(1f, 1f, SDF2Unity.Position(1, 0, 0)));
			Track(ProceduralMesh.CreatePlane(3f, 3f, Vector3.up));
			var flat = Track(ProceduralMesh.CreatePlane(1f, 1f, Vector3.up));

			AssertVector(flat.bounds.size, new Vector3(1f, 0f, 1f), "flat plane after tilted/scaled calls");
		}

		#endregion

		#region Heightmap

		[Test]
		public void Heightmap_IsCenteredOnPos_WithGazeboImageOrientation()
		{
			// 33 x 33: image top-left quadrant = 1.0, top-right quadrant = 0.4, bottom half = 0
			const int N = 33;
			var texture = Track(new Texture2D(N, N, TextureFormat.RGBA32, false));
			for (var y = 0; y < N; y++)
			{
				for (var x = 0; x < N; x++)
				{
					var top = y > N / 2 + 2;   // SetPixel rows are bottom-up
					var value = !top ? 0f : (x < N / 2 - 2 ? 1f : (x > N / 2 + 2 ? 0.4f : 0f));
					texture.SetPixel(x, y, new Color(value, value, value, 1f));
				}
			}
			texture.Apply();
			var imagePath = TempFile(".png");
			File.WriteAllBytes(imagePath, texture.EncodeToPNG());

			var heightmap = new SDFormat.Heightmap
			{
				Uri = imagePath,
				Size = new SDFormat.Math.Vector3d(8, 8, 1),
				Position = new SDFormat.Math.Vector3d(1, 2, 0),
				Sampling = 1
			};

			var link = Track(new GameObject("link"));
			var collision = new GameObject("collision") { tag = TagNames.Collision };
			collision.transform.SetParent(link.transform, false);
			collision.GenerateMesh(heightmap);

			var terrainCollider = link.GetComponentInChildren<TerrainCollider>();
			Assert.That(terrainCollider, Is.Not.Null);
			var terrainData = terrainCollider.terrainData;
			Track(terrainData);
			Assert.That(terrainData.heightmapResolution, Is.EqualTo(N), "2^n+1 image must keep its resolution");

			// terrain must span SDF pos +- size/2
			var terrainOrigin = terrainCollider.transform.position;
			var center = SDF2Unity.Position(1, 2, 0);
			AssertVector(terrainOrigin, center - new Vector3(4f, 0f, 4f), "terrain corner");

			float HeightAt(double sdfX, double sdfY)
			{
				var local = SDF2Unity.Position(sdfX, sdfY, 0) - terrainOrigin;
				return terrainData.GetInterpolatedHeight(local.x / terrainData.size.x, local.z / terrainData.size.z);
			}

			// Gazebo: image left -> -x, image top -> +y (relative to pos)
			Assert.That(HeightAt(1 - 2, 2 + 2), Is.EqualTo(1.0f).Within(0.02f), "top-left plateau");
			Assert.That(HeightAt(1 + 2, 2 + 2), Is.EqualTo(0.4f).Within(0.02f), "top-right plateau");
			Assert.That(HeightAt(1 - 2, 2 - 2), Is.EqualTo(0f).Within(0.02f), "bottom-left flat");
			Assert.That(HeightAt(1 + 2, 2 - 2), Is.EqualTo(0f).Within(0.02f), "bottom-right flat");
		}

		private string WriteHeightmapImage(int size, System.Func<int, int, float> valueAtColumnRowFromTop)
		{
			var texture = Track(new Texture2D(size, size, TextureFormat.RGBA32, false));
			for (var y = 0; y < size; y++)
			{
				for (var x = 0; x < size; x++)
				{
					var value = valueAtColumnRowFromTop(x, size - 1 - y); // SetPixel rows are bottom-up
					texture.SetPixel(x, y, new Color(value, value, value, 1f));
				}
			}
			texture.Apply();

			var imagePath = TempFile(".png");
			File.WriteAllBytes(imagePath, texture.EncodeToPNG());
			return imagePath;
		}

		private GameObject AddHeightmapChild(GameObject link, string tag, SDFormat.Heightmap heightmap)
		{
			var child = new GameObject(tag) { tag = tag };
			child.transform.SetParent(link.transform, false);
			child.GenerateMesh(heightmap);
			return child;
		}

		[Test]
		public void Heightmap_NonPowerOfTwoImage_CoversWholeTerrain()
		{
			// 50 px wide ramp along image columns (= SDF +x): 0 at the left edge, 1 at the right edge
			const int N = 50;
			var imagePath = WriteHeightmapImage(N, (column, _) => column / (float)(N - 1));

			var heightmap = new SDFormat.Heightmap
			{
				Uri = imagePath,
				Size = new SDFormat.Math.Vector3d(10, 10, 2),
				Position = new SDFormat.Math.Vector3d(0, 0, -0.5),
				Sampling = 1
			};

			var link = Track(new GameObject("link"));
			AddHeightmapChild(link, TagNames.Collision, heightmap);

			var terrainCollider = link.GetComponentInChildren<TerrainCollider>();
			var terrainData = Track(terrainCollider.terrainData);
			Assert.That(terrainData.heightmapResolution, Is.EqualTo(65), "50 px -> next 2^n + 1");
			AssertVector(terrainData.size, new Vector3(10f, 2f, 10f), "terrain size");

			var terrainOrigin = terrainCollider.transform.position;
			AssertVector(terrainOrigin, SDF2Unity.Position(0, 0, -0.5) - new Vector3(5f, 0f, 5f), "terrain corner incl. pos z");

			float HeightAt(double sdfX, double sdfY)
			{
				var local = SDF2Unity.Position(sdfX, sdfY, 0) - new Vector3(terrainOrigin.x, 0f, terrainOrigin.z);
				return terrainData.GetInterpolatedHeight(local.x / terrainData.size.x, local.z / terrainData.size.z);
			}

			// the image must stretch over the full grid, not stop at pixel 50 of 65
			foreach (var sdfY in new[] { -4.9, 0.0, 4.9 })
			{
				Assert.That(HeightAt(-5, sdfY), Is.EqualTo(0f).Within(0.03f), $"left edge y={sdfY}");
				Assert.That(HeightAt(0, sdfY), Is.EqualTo(1f).Within(0.03f), $"middle y={sdfY}");
				Assert.That(HeightAt(5, sdfY), Is.EqualTo(2f).Within(0.03f), $"right edge y={sdfY}");
			}
		}

		[Test]
		public void Heightmap_VisualSharesCollisionTerrain()
		{
			var imagePath = WriteHeightmapImage(17, (column, row) => (column + row) / 32f);
			var heightmap = new SDFormat.Heightmap
			{
				Uri = imagePath,
				Size = new SDFormat.Math.Vector3d(4, 4, 1),
				Position = new SDFormat.Math.Vector3d(0.5, -0.5, 0),
				Sampling = 1
			};

			var link = Track(new GameObject("link"));
			AddHeightmapChild(link, TagNames.Collision, heightmap);
			AddHeightmapChild(link, TagNames.Visual, heightmap);

			var terrainCollider = link.GetComponentInChildren<TerrainCollider>();
			var terrain = link.GetComponentInChildren<Terrain>();
			Assert.That(terrainCollider, Is.Not.Null);
			Assert.That(terrain, Is.Not.Null);
			Track(terrainCollider.terrainData);
			Track(terrain.materialTemplate);

			Assert.That(terrain.terrainData, Is.SameAs(terrainCollider.terrainData), "visual must reuse the collision terrain");
			AssertVector(terrain.transform.position, terrainCollider.transform.position, "visual vs collision placement");
		}

		[Test]
		public void Heightmap_Blend_PaintsLayersByHeight()
		{
			// ramp along SDF +x: terrain height 0 .. 2
			const int N = 33;
			var imagePath = WriteHeightmapImage(N, (column, _) => column / (float)(N - 1));
			var heightmap = new SDFormat.Heightmap
			{
				Uri = imagePath,
				Size = new SDFormat.Math.Vector3d(4, 4, 2),
				Sampling = 1
			};
			heightmap.Textures.Add(new SDFormat.Heightmap.Texture());
			heightmap.Textures.Add(new SDFormat.Heightmap.Texture());
			heightmap.Textures.Add(new SDFormat.Heightmap.Texture());
			heightmap.Blends.Add(new SDFormat.Heightmap.Blend { MinHeight = 0.5, FadeDistance = 0.5 });
			heightmap.Blends.Add(new SDFormat.Heightmap.Blend { MinHeight = 1.5, FadeDistance = 0 });

			var link = Track(new GameObject("link"));
			AddHeightmapChild(link, TagNames.Visual, heightmap);

			var terrain = link.GetComponentInChildren<Terrain>();
			Assert.That(terrain, Is.Not.Null);
			var terrainData = Track(terrain.terrainData);
			Track(terrain.materialTemplate);
			Assert.That(terrainData.alphamapLayers, Is.EqualTo(3));

			// Gazebo: layer 1 fades in over [0.5, 1.0], layer 2 replaces everything above 1.5
			static Vector3 Expected(float h)
			{
				var w1 = Mathf.Clamp01((h - 0.5f) / 0.5f);
				var w2 = h > 1.5f ? 1f : 0f;
				return new Vector3((1f - w1) * (1f - w2), w1 * (1f - w2), w2);
			}

			var resolution = terrainData.alphamapResolution;
			var alphamaps = terrainData.GetAlphamaps(0, 0, resolution, resolution);
			var step = 1f / (resolution - 1);
			var regions = new HashSet<int>();

			for (var zIndex = 0; zIndex < resolution; zIndex++)
			{
				var h = terrainData.GetInterpolatedHeight(0.5f, zIndex * step);
				var expected = Expected(h);
				var xIndex = resolution / 2;
				var actual = new Vector3(alphamaps[zIndex, xIndex, 0], alphamaps[zIndex, xIndex, 1], alphamaps[zIndex, xIndex, 2]);

				// alphamaps are stored as 8-bit splat textures
				Assert.That(Vector3.Distance(actual, expected), Is.LessThan(0.01f), $"layer weights at height {h:F3}: expected {expected:F3}, got {actual:F3}");
				Assert.That(actual.x + actual.y + actual.z, Is.EqualTo(1f).Within(0.01f), "weights must sum to 1");
				regions.Add(h < 0.5f ? 0 : h < 1f ? 1 : h <= 1.5f ? 2 : 3);
			}

			Assert.That(regions.Count, Is.EqualTo(4), "samples must cover dirt, fade, layer 1 and layer 2 regions");
		}

		[Test]
		public void Heightmap_WithoutBlend_UsesFirstLayer()
		{
			var imagePath = WriteHeightmapImage(17, (column, _) => column / 16f);
			var heightmap = new SDFormat.Heightmap
			{
				Uri = imagePath,
				Size = new SDFormat.Math.Vector3d(4, 4, 1),
				Sampling = 1
			};
			heightmap.Textures.Add(new SDFormat.Heightmap.Texture());
			heightmap.Textures.Add(new SDFormat.Heightmap.Texture());

			var link = Track(new GameObject("link"));
			AddHeightmapChild(link, TagNames.Visual, heightmap);

			var terrain = link.GetComponentInChildren<Terrain>();
			var terrainData = Track(terrain.terrainData);
			Track(terrain.materialTemplate);

			var resolution = terrainData.alphamapResolution;
			var alphamaps = terrainData.GetAlphamaps(0, 0, resolution, resolution);
			for (var zIndex = 0; zIndex < resolution; zIndex++)
			{
				Assert.That(alphamaps[zIndex, resolution / 2, 0], Is.EqualTo(1f).Within(0.01f));
				Assert.That(alphamaps[zIndex, resolution / 2, 1], Is.EqualTo(0f).Within(0.01f));
			}
		}

		#endregion

		#region Submesh

		// group (translate 0 1 0) -> part_a: 0.3 m cube at (0.5 0 0.25), part_b: 0.2 m cube at (-0.5 0 0.25)
		private const string PartsDae = @"<?xml version=""1.0"" encoding=""utf-8""?>
<COLLADA xmlns=""http://www.collada.org/2005/11/COLLADASchema"" version=""1.4.1"">
  <asset><unit name=""meter"" meter=""1""/><up_axis>Z_UP</up_axis></asset>
  <library_geometries>
    <geometry id=""part_a-mesh"" name=""part_a""><mesh>
      <source id=""part_a-pos""><float_array id=""part_a-pos-array"" count=""24"">-0.15 -0.15 -0.15 0.15 -0.15 -0.15 0.15 0.15 -0.15 -0.15 0.15 -0.15 -0.15 -0.15 0.15 0.15 -0.15 0.15 0.15 0.15 0.15 -0.15 0.15 0.15</float_array>
        <technique_common><accessor source=""#part_a-pos-array"" count=""8"" stride=""3""><param name=""X"" type=""float""/><param name=""Y"" type=""float""/><param name=""Z"" type=""float""/></accessor></technique_common></source>
      <vertices id=""part_a-vtx""><input semantic=""POSITION"" source=""#part_a-pos""/></vertices>
      <triangles count=""12""><input semantic=""VERTEX"" source=""#part_a-vtx"" offset=""0""/><p>0 2 1 0 3 2 4 5 6 4 6 7 0 1 5 0 5 4 1 2 6 1 6 5 2 3 7 2 7 6 3 0 4 3 4 7</p></triangles>
    </mesh></geometry>
    <geometry id=""part_b-mesh"" name=""part_b""><mesh>
      <source id=""part_b-pos""><float_array id=""part_b-pos-array"" count=""24"">-0.1 -0.1 -0.1 0.1 -0.1 -0.1 0.1 0.1 -0.1 -0.1 0.1 -0.1 -0.1 -0.1 0.1 0.1 -0.1 0.1 0.1 0.1 0.1 -0.1 0.1 0.1</float_array>
        <technique_common><accessor source=""#part_b-pos-array"" count=""8"" stride=""3""><param name=""X"" type=""float""/><param name=""Y"" type=""float""/><param name=""Z"" type=""float""/></accessor></technique_common></source>
      <vertices id=""part_b-vtx""><input semantic=""POSITION"" source=""#part_b-pos""/></vertices>
      <triangles count=""12""><input semantic=""VERTEX"" source=""#part_b-vtx"" offset=""0""/><p>0 2 1 0 3 2 4 5 6 4 6 7 0 1 5 0 5 4 1 2 6 1 6 5 2 3 7 2 7 6 3 0 4 3 4 7</p></triangles>
    </mesh></geometry>
  </library_geometries>
  <library_visual_scenes>
    <visual_scene id=""Scene"" name=""Scene"">
      <node id=""group"" name=""group"" type=""NODE""><translate>0 1 0</translate>
        <node id=""part_a"" name=""part_a"" type=""NODE""><translate>0.5 0 0.25</translate><instance_geometry url=""#part_a-mesh""/></node>
        <node id=""part_b"" name=""part_b"" type=""NODE""><translate>-0.5 0 0.25</translate><instance_geometry url=""#part_b-mesh""/></node>
      </node>
    </visual_scene>
  </library_visual_scenes>
  <scene><instance_visual_scene url=""#Scene""/></scene>
</COLLADA>";

		private static string BoxGeometryDae(string id, float hx, float hy, float hz)
		{
			var p = new[]
			{
				-hx, -hy, -hz, hx, -hy, -hz, hx, hy, -hz, -hx, hy, -hz,
				-hx, -hy, hz, hx, -hy, hz, hx, hy, hz, -hx, hy, hz
			};
			var positions = string.Join(" ", System.Array.ConvertAll(p, v => v.ToString(System.Globalization.CultureInfo.InvariantCulture)));
			return $@"<geometry id=""{id}-mesh"" name=""{id}""><mesh>
      <source id=""{id}-pos""><float_array id=""{id}-pos-array"" count=""24"">{positions}</float_array>
        <technique_common><accessor source=""#{id}-pos-array"" count=""8"" stride=""3""><param name=""X"" type=""float""/><param name=""Y"" type=""float""/><param name=""Z"" type=""float""/></accessor></technique_common></source>
      <vertices id=""{id}-vtx""><input semantic=""POSITION"" source=""#{id}-pos""/></vertices>
      <triangles count=""12""><input semantic=""VERTEX"" source=""#{id}-vtx"" offset=""0""/><p>0 2 1 0 3 2 4 5 6 4 6 7 0 1 5 0 5 4 1 2 6 1 6 5 2 3 7 2 7 6 3 0 4 3 4 7</p></triangles>
    </mesh></geometry>";
		}

		// outer (rotate 90 deg about z) -> inner (translate 1 0 0) -> bar: 0.4 x 0.1 x 0.1 box at (0.5 0 0)
		// => bar center (0 1.5 0), long side along SDF y
		private static readonly string NestedDae = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<COLLADA xmlns=""http://www.collada.org/2005/11/COLLADASchema"" version=""1.4.1"">
  <asset><unit name=""meter"" meter=""1""/><up_axis>Z_UP</up_axis></asset>
  <library_geometries>
    {BoxGeometryDae("bar", 0.2f, 0.05f, 0.05f)}
  </library_geometries>
  <library_visual_scenes>
    <visual_scene id=""Scene"" name=""Scene"">
      <node id=""outer"" name=""outer"" type=""NODE""><rotate>0 0 1 90</rotate>
        <node id=""inner"" name=""inner"" type=""NODE""><translate>1 0 0</translate>
          <node id=""bar"" name=""bar"" type=""NODE""><translate>0.5 0 0</translate><instance_geometry url=""#bar-mesh""/></node>
        </node>
      </node>
    </visual_scene>
  </library_visual_scenes>
  <scene><instance_visual_scene url=""#Scene""/></scene>
</COLLADA>";

		private string WriteDae(string content)
		{
			var meshPath = TempFile(".dae");
			File.WriteAllText(meshPath, content);
			return meshPath;
		}

		private GameObject LoadSubmesh(string meshPath, string submesh, bool center, SDFormat.Math.Vector3d? scale = null)
		{
			var mesh = new SDFormat.Mesh { Uri = meshPath, Submesh = submesh, CenterSubmesh = center };
			if (scale != null)
			{
				mesh.Scale = scale.Value;
			}

			var visual = Track(new GameObject("visual") { tag = TagNames.Visual });
			LoadPipelineTestUtil.Drive(visual.GenerateMesh(mesh));
			return visual;
		}

		private Bounds LoadSubmeshBounds(bool center)
		{
			return LoadSubmeshBounds(WriteDae(PartsDae), "part_a", center);
		}

		private Bounds LoadSubmeshBounds(string meshPath, string submesh, bool center, SDFormat.Math.Vector3d? scale = null)
		{
			var visual = LoadSubmesh(meshPath, submesh, center, scale);

			var meshFilters = visual.GetComponentsInChildren<MeshFilter>(true);
			Assert.That(meshFilters, Is.Not.Empty, $"submesh {submesh} was not loaded");

			var bounds = new Bounds();
			var first = true;
			foreach (var meshFilter in meshFilters)
			{
				foreach (var vertex in meshFilter.sharedMesh.vertices)
				{
					var point = meshFilter.transform.TransformPoint(vertex);
					if (first)
					{
						bounds = new Bounds(point, Vector3.zero);
						first = false;
					}
					else
					{
						bounds.Encapsulate(point);
					}
				}
			}
			return bounds;
		}

		[Test]
		public void Submesh_WithoutCenter_KeepsAncestorTransforms()
		{
			var bounds = LoadSubmeshBounds(false);

			// part_a sits at group(0 1 0) + part_a(0.5 0 0.25) in the mesh file
			AssertVector(bounds.center, SDF2Unity.Position(0.5, 1, 0.25), "submesh center");
			Assert.That(bounds.size.x, Is.EqualTo(0.3f).Within(Tolerance), "only part_a must be loaded");
		}

		[Test]
		public void Submesh_WithCenter_IsCenteredOnOrigin()
		{
			var bounds = LoadSubmeshBounds(true);

			AssertVector(bounds.center, Vector3.zero, "submesh center");
			Assert.That(bounds.size.x, Is.EqualTo(0.3f).Within(Tolerance));
		}

		[Test]
		public void Submesh_NestedRotatedAncestors_AreAccumulated()
		{
			var bounds = LoadSubmeshBounds(WriteDae(NestedDae), "bar", false);

			AssertVector(bounds.center, SDF2Unity.Position(0, 1.5, 0), "submesh center");
			// the long side follows the 90 deg ancestor rotation onto SDF y (= Unity x)
			AssertVector(bounds.size, new Vector3(0.4f, 0.1f, 0.1f), "submesh size");
		}

		[Test]
		public void Submesh_CenterWithRotatedAncestors_KeepsOrientation()
		{
			var bounds = LoadSubmeshBounds(WriteDae(NestedDae), "bar", true);

			AssertVector(bounds.center, Vector3.zero, "submesh center");
			AssertVector(bounds.size, new Vector3(0.4f, 0.1f, 0.1f), "centering must not drop the rotation");
		}

		[TestCase(false)]
		[TestCase(true)]
		public void Submesh_Scale_IsAppliedInSdfAxes(bool center)
		{
			var scale = new SDFormat.Math.Vector3d(1, 2, 3);
			var bounds = LoadSubmeshBounds(WriteDae(PartsDae), "part_a", center, scale);

			var expectedCenter = center ? Vector3.zero : SDF2Unity.Position(0.5 * 1, 1 * 2, 0.25 * 3);
			AssertVector(bounds.center, expectedCenter, "scaled submesh center");
			// 0.3 m cube scaled by SDF (1, 2, 3) -> Unity (x = SDF y, y = SDF z, z = SDF x)
			AssertVector(bounds.size, new Vector3(0.6f, 0.9f, 0.3f), "scaled submesh size");
		}

		[Test]
		public void Submesh_Missing_LoadsNoGeometry()
		{
			var visual = LoadSubmesh(WriteDae(PartsDae), "no_such_part", false);

			Assert.That(visual.GetComponentsInChildren<MeshFilter>(true), Is.Empty);
		}

		[Test]
		public void Submesh_CenteredLoad_DoesNotLeakIntoCachedMesh()
		{
			var meshPath = WriteDae(PartsDae);

			var centered = LoadSubmeshBounds(meshPath, "part_a", true);
			AssertVector(centered.center, Vector3.zero, "centered load");

			// same file + submesh is served from the mesh cache
			var original = LoadSubmeshBounds(meshPath, "part_a", false);
			AssertVector(original.center, SDF2Unity.Position(0.5, 1, 0.25), "uncentered load after a centered one");
		}

		#endregion
	}
}

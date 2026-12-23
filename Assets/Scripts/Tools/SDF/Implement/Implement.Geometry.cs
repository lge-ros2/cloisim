/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections;
using UE = UnityEngine;
using Debug = UnityEngine.Debug;

namespace SDFormat
{
	namespace Implement
	{
		public static class Geometry
		{
			private static bool IsVisualObject(in UE.GameObject target)
			{
				return target.CompareTag(TagNames.Visual);
			}

			/// <summary>Set mesh from external source</summary>
			public static IEnumerator GenerateMesh(this UE.GameObject targetParentObject, Mesh obj)
			{
				UE.GameObject loadedObject = null;
				yield return MeshLoader.CreateMeshObject(obj.Uri, o => loadedObject = o, obj.Submesh);

				if (loadedObject == null)
				{
					Debug.LogWarning($"Cannot load mesh: {obj.Uri}");
				}
				else
				{
					if (!string.IsNullOrEmpty(obj.Submesh) && obj.CenterSubmesh)
					{
						CenterMeshVertices(loadedObject.transform);
					}

					loadedObject.transform.localScale = SDF2Unity.Scale(obj.Scale);
					loadedObject.transform.SetParent(targetParentObject.transform, false);
				}
			}

			/// <summary>
			/// SDF submesh &lt;center&gt;: move the vertices so their bounding-box center is the mesh origin,
			/// which discards the translation the submesh had inside the mesh file.
			/// </summary>
			private static void CenterMeshVertices(UE.Transform meshRoot)
			{
				var worldToRoot = meshRoot.worldToLocalMatrix;
				var hasBounds = false;
				var rootBounds = new UE.Bounds();

				foreach (var meshFilter in meshRoot.GetComponentsInChildren<UE.MeshFilter>(true))
				{
					var mesh = meshFilter.sharedMesh;
					if (mesh == null)
					{
						continue;
					}

					var toRoot = worldToRoot * meshFilter.transform.localToWorldMatrix;
					foreach (var vertex in mesh.vertices)
					{
						var point = toRoot.MultiplyPoint3x4(vertex);

						if (hasBounds)
						{
							rootBounds.Encapsulate(point);
						}
						else
						{
							rootBounds = new UE.Bounds(point, UE.Vector3.zero);
							hasBounds = true;
						}
					}
				}

				if (!hasBounds)
				{
					return;
				}

				foreach (UE.Transform child in meshRoot)
				{
					child.localPosition -= rootBounds.center;
				}
			}

			public static void GenerateMesh(this UE.GameObject targetParentObject, in Heightmap obj)
			{
				var heightmapObject = new UE.GameObject("Heightmap");
				var isVisualMesh = IsVisualObject(targetParentObject);

				heightmapObject.transform.SetParent(targetParentObject.transform, false);
				var terrainSize = heightmapObject.GenerateHeightMap(obj, isVisualMesh);

				// Unity terrain grows from its corner; an SDF heightmap is centered on <pos>.
				var cornerOffset = new UE.Vector3(terrainSize.x, 0f, terrainSize.z) * 0.5f;
				heightmapObject.transform.localPosition = obj.Position.ToUnity() - cornerOffset;
			}

			//
			// Summary: Set primitive mesh from SdFormat geometry
			//
			public static void GenerateMesh(this UE.GameObject targetParentObject, in SDFormat.Geometry geometry)
			{
				var isVisualMesh = IsVisualObject(targetParentObject);
				var createdObject = new UE.GameObject("Primitive Mesh")
				{
					tag = TagNames.Geometry
				};

				UE.Mesh mesh = null;

				switch (geometry.Type)
				{
					case GeometryType.Box:
					{
						var scale = SDF2Unity.Scale(geometry.BoxShape.Size);
						mesh = ProceduralMesh.CreateBox(scale.x, scale.y, scale.z);
						break;
					}
					case GeometryType.Sphere:
					{
						var resolution = isVisualMesh ? 30 : 15;
						mesh = ProceduralMesh.CreateSphere((float)geometry.SphereShape.Radius, resolution, resolution);
						break;
					}
					case GeometryType.Capsule:
					{
						mesh = ProceduralMesh.CreateCapsule((float)geometry.CapsuleShape.Radius, SDF2Unity.CapsuleHeight(geometry.CapsuleShape));
						break;
					}
					case GeometryType.Cylinder:
					{
						var radius = (float)geometry.CylinderShape.Radius;
						var length = (float)geometry.CylinderShape.Length;
						if (!isVisualMesh && Lge.PhysicsBackend.PhysX5.PhysicsBackendInfo.IsActive)
						{
							// Cook at unit scale so the convex hull tolerance does not discard small wheel facets.
							mesh = ProceduralMesh.CreateCylinder(1f, 1f, 96);
							createdObject.transform.localScale = new UE.Vector3(radius, length, radius);
						}
						else
						{
							mesh = ProceduralMesh.CreateCylinder(radius, length, 72);
						}
						break;
					}
					case GeometryType.Plane:
					{
						var normal = geometry.PlaneShape.Normal.ToUnity();
						var size = SDF2Unity.Size(geometry.PlaneShape.Size);
						mesh = ProceduralMesh.CreatePlane(size.x, size.y, normal);
						break;
					}
					case GeometryType.Polyline:
					{
						mesh = ProceduralMesh.CreatePolylines(geometry.PolylineShape);
						break;
					}
					case GeometryType.Ellipsoid:
					{
						var radii = SDF2Unity.Scale(geometry.EllipsoidShape.Radii);
						mesh = ProceduralMesh.CreateSphere(radii);
						break;
					}
					case GeometryType.Cone:
					{
						mesh = ProceduralMesh.CreateCone(0f, (float)geometry.ConeShape.Radius, (float)geometry.ConeShape.Length, 72);
						break;
					}
					case GeometryType.Image:
						Debug.LogWarning("Image geometry type is not supported.");
						break;
					default:
						Debug.Log("Wrong GeometryType!!!");
						break;
				}

				if (mesh != null)
				{
					mesh.RecalculateNormals();
					mesh.RecalculateTangents();
					mesh.RecalculateBounds();
					mesh.RecalculateUVDistributionMetrics();
					mesh.Optimize();

					var meshFilter = createdObject.AddComponent<UE.MeshFilter>();
					meshFilter.sharedMesh = mesh;
				}

				createdObject.transform.SetParent(targetParentObject.transform, false);
			}
		}
	}
}
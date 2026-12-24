/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */
#define ENABLE_MERGE_COLLIDER

using System.Collections;
using System.Globalization;
using Lge.PhysicsBackend.PhysX5;
using UE = UnityEngine;
using MCCookingOptions = UnityEngine.MeshColliderCookingOptions;

namespace SDFormat
{
	namespace Implement
	{
		public static class Collision
		{
			public static readonly int PlaneLayerIndex = UE.LayerMask.NameToLayer(LayerNames.Plane);

			private static readonly bool UseVHACD = true; // Experimental parameters

			private static readonly float DynamicFrictionRatio = 0.95f;

			public static readonly MCCookingOptions CookingOptions =
					MCCookingOptions.EnableMeshCleaning |
					// MCCookingOptions.InflateConvexMesh|
					MCCookingOptions.CookForFasterSimulation |
					MCCookingOptions.WeldColocatedVertices |
					MCCookingOptions.UseFastMidphase;

			private static readonly float DegenerateTriangleArea = 1e-14f;

			/// <summary>
			/// Remove degenerate triangles (zero/near-zero area) from a mesh
			/// to prevent PhysX "cleaning the mesh failed" warnings.
			/// </summary>
			private static UE.Mesh CleanMesh(UE.Mesh source, UE.Component owner)
			{
				if (source == null)
					return source;

				var srcVertices = source.vertices;
				var srcTriangles = source.triangles;

				if (srcTriangles.Length < 3)
					return null;

				var cleanIndices = new System.Collections.Generic.List<int>(srcTriangles.Length);

				for (var i = 0; i < srcTriangles.Length; i += 3)
				{
					var v0 = srcVertices[srcTriangles[i]];
					var v1 = srcVertices[srcTriangles[i + 1]];
					var v2 = srcVertices[srcTriangles[i + 2]];

					// Check for degenerate triangle (zero area via cross product magnitude)
					var cross = UE.Vector3.Cross(v1 - v0, v2 - v0);
					if (cross.sqrMagnitude <= DegenerateTriangleArea)
						continue;

					cleanIndices.Add(srcTriangles[i]);
					cleanIndices.Add(srcTriangles[i + 1]);
					cleanIndices.Add(srcTriangles[i + 2]);
				}

				if (cleanIndices.Count == srcTriangles.Length)
					return source; // no degenerate triangles found

				var removedCount = (srcTriangles.Length - cleanIndices.Count) / 3;
				LoadLog.ForModel(owner, "CleanMesh", $"{source.name}: removed {removedCount} degenerate triangle(s)", UE.LogType.Warning);

				if (cleanIndices.Count == 0)
				{
					UE.Debug.LogWarning($"CleanMesh({source.name}): all triangles are degenerate, skipping");
					return null;
				}

				var cleanMesh = new UE.Mesh
				{
					name = source.name,
					indexFormat = source.indexFormat,
					vertices = srcVertices,
					normals = source.normals,
					uv = source.uv,
					triangles = cleanIndices.ToArray()
				};
				cleanMesh.RecalculateBounds();

				return cleanMesh;
			}

			private static void KeepUnmergedMeshes(ref UE.MeshFilter[] meshFilters)
			{
				foreach (var meshFilter in meshFilters)
				{
					var cleanedMesh = CleanMesh(meshFilter.sharedMesh, meshFilter);
					if (cleanedMesh == null)
						continue;

					var meshObject = meshFilter.gameObject;
					var meshCollider = meshObject.AddComponent<UE.MeshCollider>();
					meshCollider.sharedMesh = cleanedMesh;
					meshCollider.convex = false;
					meshCollider.cookingOptions = CookingOptions;
				}
			}

			private static void MergeCollider(this UE.GameObject targetObject)
			{
				var geometryWorldToLocalMatrix = targetObject.transform.worldToLocalMatrix;
				var meshColliders = targetObject.GetComponentsInChildren<UE.MeshCollider>();

				if (meshColliders.Length == 0)
					return;

				var mergedMesh = meshColliders.MergeMeshes(geometryWorldToLocalMatrix);

				for (var index = 0; index < meshColliders.Length; index++)
				{
					UE.Object.Destroy(meshColliders[index]);
				}

				var transformObjects = targetObject.GetComponentsInChildren<UE.Transform>();
				for (var index = 1; index < transformObjects.Length; index++)
				{
					UE.Object.Destroy(transformObjects[index].gameObject);
				}

				var cleanedMergedMesh = CleanMesh(mergedMesh, targetObject.transform);
				if (cleanedMergedMesh != null)
				{
					var mergedMeshCollider = targetObject.AddComponent<UE.MeshCollider>();
					mergedMeshCollider.sharedMesh = cleanedMergedMesh;
					mergedMeshCollider.convex = false;
					mergedMeshCollider.cookingOptions = CookingOptions;
					mergedMeshCollider.hideFlags |= UE.HideFlags.NotEditable;
				}
			}

			public static IEnumerator MakeCollisionAsync(this UE.GameObject targetObject)
			{
				var modelHelper = targetObject.GetComponentInParent<Helper.Model>();
				// UE.Debug.Log(modelHelper.name + " MakeCollision");

				var meshFilters = targetObject.GetComponentsInChildren<UE.MeshFilter>();

				// Skip for Primitive Mesh or static model
				if (UseVHACD &&
					targetObject.name != "Primitive Mesh" &&
					modelHelper.isStatic == false)
				{
					yield return VHACD.ApplyAsync(meshFilters);
				}
				else
				{
					if (targetObject.GetComponent<UE.Collider>() == null)
					{
						KeepUnmergedMeshes(ref meshFilters);

#if ENABLE_MERGE_COLLIDER
						targetObject.MergeCollider();
#endif
					}
				}

				RemoveRenderers(ref meshFilters);
			}

			private static void RemoveRenderers(ref UE.MeshFilter[] meshFilters)
			{
				foreach (var meshFilter in meshFilters)
				{
					if (meshFilter == null)
						continue;

					var meshRenderer = meshFilter.GetComponent<UE.MeshRenderer>();
					if (meshRenderer != null)
					{
						// UE.Debug.LogWarning($"{meshFilter.name} MeshRenderer should not exist");
						UE.Object.Destroy(meshRenderer);
					}
					UE.Object.Destroy(meshFilter);
				}
			}

			public static void RemoveRenderers(UE.GameObject targetObject)
			{
				var meshFilters = targetObject.GetComponentsInChildren<UE.MeshFilter>();
				RemoveRenderers(ref meshFilters);
			}

			public static void ApplyCompliantContact(UE.GameObject target, OdeContact contact)
			{
				if (!PhysicsBackendInfo.IsActive || CLOiSimEnv.IsSet(CLOiSimEnv.PhysXCompliantContact, "0"))
					return;

				// The parser supplies kp=1e12 even when the XML only specifies other ODE options.
				var kp = contact.Element?.FindElement("kp");
				var kd = contact.Element?.FindElement("kd");
				if (kp == null && kd == null)
					return;

				var damping = (float)contact.Kd;
				if (!float.TryParse(kp?.Value?.GetAsString(), NumberStyles.Float, CultureInfo.InvariantCulture,
						out var stiffness) || !float.IsFinite(stiffness) || stiffness <= 0f ||
					(kd != null && !float.TryParse(kd.Value?.GetAsString(), NumberStyles.Float,
						CultureInfo.InvariantCulture, out damping)) || !float.IsFinite(damping) || damping < 0f)
				{
					UE.Debug.LogWarning($"[PhysX5] {target.name}: expected explicit kp > 0 and kd >= 0; retaining rigid contact.", target);
					return;
				}

				var colliders = target.GetComponentsInChildren<UE.Collider>();
				if (colliders.Length == 0)
					UE.Debug.LogWarning($"[PhysX5] {target.name}: no collider for compliant contact.", target);
				foreach (var collider in colliders)
				{
					var result = PhysX5Native.SetCompliantContact(collider, stiffness, damping);
					if (result != PhysX5Native.Result.Ok)
					{
						UE.Debug.LogWarning($"[PhysX5] {target.name}: compliant contact failed ({result}); requires side channel v5.", collider);
						continue;
					}
					LoadLog.ForModel(target.transform, "PhysX5 Compliant Contact",
						$"{target.name}: compliant contact kp={stiffness} kd={damping}");
				}
			}

			public static void SetSurfaceFriction(this UE.GameObject targetObject, in Surface surface)
			{
				var material = new UE.PhysicsMaterial();

				if (surface != null)
				{
					material.name = "SDF Surface Friction";

					material.bounciness = 0;

					if (surface.BounceInfo != null)
					{
						material.bounciness = (float)surface.BounceInfo.RestitutionCoefficient;
						material.bounceCombine = UE.PhysicsMaterialCombine.Maximum;
					}

					if (surface.FrictionInfo != null)
					{
						if (surface.FrictionInfo.Ode != null)
						{
							var mu = (float)surface.FrictionInfo.Ode.Mu;
							var mu2 = (float)surface.FrictionInfo.Ode.Mu2;
							var combinedMu = 2f * mu * mu2 / (mu + mu2);

							material.staticFriction = combinedMu;
							material.dynamicFriction = combinedMu * DynamicFrictionRatio;
							material.frictionCombine = UE.PhysicsMaterialCombine.Multiply;

							if (surface.FrictionInfo.Ode.Slip1 > 0 || surface.FrictionInfo.Ode.Slip2 > 0)
							{
								UE.Debug.LogWarning(
									$"Surface has ODE slip values (slip1={surface.FrictionInfo.Ode.Slip1}, slip2={surface.FrictionInfo.Ode.Slip2}) " +
									"which Unity PhysX cannot represent directly.");
							}
						}
					}
					else
					{
						material.frictionCombine = UE.PhysicsMaterialCombine.Average;
					}

					material.bounceCombine = UE.PhysicsMaterialCombine.Average;
				}
				else
				{
					// Stone Material
					material.name = "Stone";
					material.dynamicFriction = 0.6f;
					material.staticFriction = 0.6f;
					material.bounciness = 0.0f;
					material.frictionCombine = UE.PhysicsMaterialCombine.Average;
					material.bounceCombine = UE.PhysicsMaterialCombine.Average;

#if false
					// Rubber Material
					material.name = "Rubber";
					material.dynamicFriction = 0.8f;
					material.staticFriction = 0.9f;
					material.bounciness = 0.8f;
					material.frictionCombine = UE.PhysicMaterialCombine.Maximum;
					material.bounceCombine = UE.PhysicMaterialCombine.Average;

					// Ice Material
					material.name = "Ice";
					material.dynamicFriction = 0.05f;
					material.staticFriction = 0.1f;
					material.bounciness = 0.05f;
					material.frictionCombine = UE.PhysicMaterialCombine.Multiply;
					material.bounceCombine = UE.PhysicMaterialCombine.Multiply;

					// Wood Material
					material.name = "Wood";
					material.dynamicFriction = 0.475f;
					material.staticFriction = 0.475f;
					material.bounciness = 0f;
					material.frictionCombine = UE.PhysicMaterialCombine.Average;
					material.bounceCombine = UE.PhysicMaterialCombine.Average;

					// Metal Material
					material.name = "Metal";
					material.dynamicFriction = 0.15f;
					material.staticFriction = 0.2f;
					material.bounciness = 0f;
					material.frictionCombine = UE.PhysicMaterialCombine.Minimum;
					material.bounceCombine = UE.PhysicMaterialCombine.Average;

					// Mud Material
					material.name = "Mud";
					material.dynamicFriction = 1f;
					material.staticFriction = 0.9f;
					material.bounciness = 0f;
					material.frictionCombine = UE.PhysicMaterialCombine.Minimum;
					material.bounceCombine = UE.PhysicMaterialCombine.Minimum;
#endif

					material.name = "(default) " + material.name;
				}

				// Set physics materials
				foreach (var meshCollider in targetObject.GetComponentsInChildren<UE.Collider>())
				{
					meshCollider.material = material;
				}
			}
		}
	}
}
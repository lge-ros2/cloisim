/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using UE = UnityEngine;
using UEAI = UnityEngine.AI;

namespace SDFormat
{
	namespace Helper
	{
		public class Model : Base
		{
			[UE.Header("NavMeshObstacle Parameters")]
			private float CarvingMoveThreshold = 0.1f;
			private float CarvingTimeToStationary = 0.3f;

			[UE.Header("Properties")]
			public string modelNameInPath = string.Empty;
			public bool hasRootArticulationBody;

			// Filesystem source used to (re-)import this model via Main.LoadModel(),
			// populated for models loaded through the model list or Ctrl+V clone.
			// Empty for models that came from a world file's inline/<include> definition.
			public string sourcePath = string.Empty;
			public string sourceFilename = string.Empty;

			[UE.Header("SDF Properties")]
			public bool isStatic;
			public bool isNested;

			new protected void Start()
			{
				base.Start();
			}

			// Called by the importer once this model, its links and nested models exist (before joints and poses),
			// and refreshed again in SpecifyPose() once joints, fixed-joint leaf AB drops, and poses are finalized.
			// Not done in Start(): an import spans many frames, so Start() may run while the model is still incomplete.
			public void OnImportCompleted()
			{
				if (isStatic)
				{
					// if parent model has static option, make it all static in children
					ConvertToStaticLink();
				}
				else
				{
					if (IsFirstChild)
					{
						var childArticulationBodies = GetComponentsInChildren<UE.ArticulationBody>(true);

						if (childArticulationBodies.Length == 1 && childArticulationBodies[0].gameObject == gameObject)
						{
							// remove root articulation body if there are no articulation body in children
							childArticulationBodies[0].enabled = false;
							DestroyImmediate(childArticulationBodies[0]);
							hasRootArticulationBody = false;
						}
						else if (childArticulationBodies.Length > 1)
						{
							hasRootArticulationBody = true;
						}
						else
						{
							hasRootArticulationBody = false;
						}
					}

					if (hasRootArticulationBody)
					{
						var carveOnlyStationary = !IsRobotModel();
						AddNavMeshObstalce(carveOnlyStationary);
					}
					else if (TryGetComponent<UEAI.NavMeshObstacle>(out var existingObstacle))
					{
						DestroyImmediate(existingObstacle);
					}
				}
			}

			// Collision renderers are Destroy()ed at the end of the frame once colliders are built,
			// so skip any renderer under a Collision ancestor to keep obstacle bounds visual-only.
			private static bool IsUnderCollision(UE.Transform target)
			{
				for (var current = target; current != null; current = current.parent)
				{
					if (current.CompareTag(TagNames.Collision))
					{
						return true;
					}
				}

				return false;
			}

			private void AddNavMeshObstalce(in bool carveOnlyStationary)
			{
				var bounds = new UE.Bounds();
				var hasBounds = false;
				var renderers = transform.GetComponentsInChildren<UE.Renderer>();
				for (var i = 0; i < renderers.Length; i++)
				{
					if (IsUnderCollision(renderers[i].transform))
					{
						continue;
					}

					var rendererBounds = renderers[i].bounds;
					if (rendererBounds.size == UE.Vector3.zero)
					{
						continue;
					}

					if (!hasBounds)
					{
						bounds = rendererBounds;
						hasBounds = true;
					}
					else
					{
						bounds.Encapsulate(rendererBounds);
					}
				}

				if (!TryGetComponent<UEAI.NavMeshObstacle>(out var navMeshObstacle))
				{
					navMeshObstacle = gameObject.AddComponent<UEAI.NavMeshObstacle>();
				}

				navMeshObstacle.carving = true;
				navMeshObstacle.carveOnlyStationary = carveOnlyStationary;
				navMeshObstacle.carvingMoveThreshold = CarvingMoveThreshold;
				navMeshObstacle.carvingTimeToStationary = CarvingTimeToStationary;

				var localSize = hasBounds ? UE.Quaternion.Inverse(transform.rotation) * bounds.size : UE.Vector3.zero;
				navMeshObstacle.size = new UE.Vector3(
					UE.Mathf.Abs(localSize.x),
					UE.Mathf.Abs(localSize.y),
					UE.Mathf.Abs(localSize.z));
			}

			private bool IsRobotModel()
			{
				// Root ArticulationBody (index 0) + 1 link (index 1) is a single-body prop;
				// 2+ links (3+ bodies total) indicates an articulated robot. Counting bodies
				// instead of checking body.index > 1 also works while bodies are disabled
				// (Unity reports index == -1 before SpecifyPose() enables them).
				return GetComponentsInChildren<UE.ArticulationBody>(true).Length > 2;
			}

			private void ConvertToStaticLink()
			{
				gameObject.isStatic = true;

				foreach (var childGameObject in GetComponentsInChildren<UE.Transform>())
				{
					childGameObject.gameObject.isStatic = true;
				}

				foreach (var childArticulationBody in GetComponentsInChildren<UE.ArticulationBody>())
				{
					if (childArticulationBody.isRoot)
					{
						childArticulationBody.immovable = true;
					}
				}
			}

			void LateUpdate()
			{
				SetPose(transform.localPosition, transform.localRotation, 1);
				StoreWorldPoseSnapshot(transform.position, transform.rotation);
			}
		}
	}
}
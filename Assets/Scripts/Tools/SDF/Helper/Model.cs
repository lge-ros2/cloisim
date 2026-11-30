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

			// Called by the importer once this model, its links and nested models exist (before joints and poses).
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
						var childArticulationBodies = GetComponentsInChildren<UE.ArticulationBody>();

						if (childArticulationBodies.Length == 1 && childArticulationBodies[0].index == 0)
						{
							// remove root articulation body if there are no articulation body in children
							Destroy(childArticulationBodies[0]);
							hasRootArticulationBody = false;
						}
						else if (childArticulationBodies.Length > 1)
						{
							hasRootArticulationBody = true;
						}
					}

					if (hasRootArticulationBody)
					{
						var carveOnlyStationary = IsRobotModel() ? false : true;
						AddNavMeshObstalce(carveOnlyStationary);
					}
				}
			}

			private void AddNavMeshObstalce(in bool carveOnlyStationary)
			{
				var bounds = new UE.Bounds();
				var renderers = transform.GetComponentsInChildren<UE.Renderer>();
				for (var i = 0; i < renderers.Length; i++)
				{
					bounds.Encapsulate(renderers[i].bounds.size);
				}

				var navMeshObstacle = gameObject.AddComponent<UEAI.NavMeshObstacle>();
				navMeshObstacle.carving = true;
				navMeshObstacle.carveOnlyStationary = carveOnlyStationary;
				navMeshObstacle.carvingMoveThreshold = CarvingMoveThreshold;
				navMeshObstacle.carvingTimeToStationary = CarvingTimeToStationary;
				navMeshObstacle.size = transform.rotation * bounds.size;
			}

			private bool IsRobotModel()
			{
				var artBodies = GetComponentsInChildren<UE.ArticulationBody>();
				var artMaxIndex = 0;
				foreach (var artBody in artBodies)
				{
					if (artBody.index > artMaxIndex)
					{
						artMaxIndex = artBody.index;
					}
				}

				return (artMaxIndex > 1) ? true : false;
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
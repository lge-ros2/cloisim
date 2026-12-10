/*
 * Copyright (c) 2024 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using UnityEngine.UI;
using UnityEngine;
using UnityEngine.InputSystem;

public class ModelImporter : MonoBehaviour
{
	private GameObject _modelList = null;
	private Transform _targetObject = null;

	#region variables for the object with articulation body
	private ArticulationBody _rootArticulationBody = null;
	#endregion

	private const float DeployOffsetMargin = 0.08f;

	// Corners of the renderer/collider world AABBs captured at deploy start,
	// relative to the model pivot, in the model's rotation at that time.
	private readonly List<Vector3> _deployExtentPoints = new();
	private Quaternion _deployBaseRotation = Quaternion.identity;

	private Rigidbody _rootRigidbody = null;

	private Transform _targetObjectForCopy = null;

	[SerializeField]
	private float _maxRayDistance = 60.0f;

	void Awake()
	{
		_modelList = Main.UIMainCanvas.transform.Find("ModelList").gameObject;
	}

	public void ToggleModelList()
	{
		ShowModelList(!_modelList.activeSelf);
	}

	public void ShowModelList(in bool open)
	{
		_modelList.SetActive(open);
		Main.CameraControl.BlockMouseWheelControl(open);
	}

	private void ClearUIModelList()
	{
		if (_modelList != null)
		{
			// Update UI Model list
			var viewport = _modelList.transform.GetChild(0);
			var contentList = viewport.GetChild(0).gameObject;
			foreach (var child in contentList.GetComponentsInChildren<Button>())
			{
				Destroy(child.gameObject);
			}
		}
	}

	public void UpdateUIModelList(in SDFormat.ResourceModelTable resourceModelTable)
	{
		if (_modelList == null)
		{
			Debug.LogWarning("_modelList is null");
			return;
		}

		ClearUIModelList();

		// Update UI Model list
		var viewport = _modelList.transform.GetChild(0);
		var contentList = viewport.GetChild(0).gameObject;
		var buttonTemplate = viewport.Find("ButtonTemplate").gameObject;

		string lastFolderName = null;

		foreach (var item in resourceModelTable)
		{
			var itemValue = item.Value;

			var folderName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(itemValue.path));
			if (folderName != lastFolderName)
			{
				lastFolderName = folderName;

				var headerButton = Instantiate(buttonTemplate);
				headerButton.SetActive(true);
				headerButton.transform.SetParent(contentList.transform, false);

				var headerText = headerButton.GetComponentInChildren<Text>();
				headerText.text = "[" + folderName + "]";
				headerText.color = new Color(1f, 0.85f, 0.2f);
				headerText.fontStyle = FontStyle.Bold;

				var headerButtonComponent = headerButton.GetComponentInChildren<Button>();
				headerButtonComponent.interactable = false;

				var headerImage = headerButton.GetComponent<Image>();
				if (headerImage != null)
				{
					headerImage.color = new Color(0.15f, 0.15f, 0.15f, 1f);
				}
			}

			var duplicatedButton = Instantiate(buttonTemplate);
			duplicatedButton.SetActive(true);
			duplicatedButton.transform.SetParent(contentList.transform, false);

			var textComponent = duplicatedButton.GetComponentInChildren<Text>();
			textComponent.text = itemValue.configName;

			var buttonComponent = duplicatedButton.GetComponentInChildren<Button>();
			buttonComponent.onClick.AddListener(delegate ()
			{
				// Debug.Log(itemValue.configName + ", " + itemValue.FullName + ", " + itemValue.sdfFileName);
				StartCoroutine(Main.Instance.LoadModel(itemValue.path, itemValue.filename));
			});
		}
	}

	private static bool TryResolveModelSource(SDFormat.Helper.Model modelHelper, out string sourcePath, out string sourceFilename)
	{
		if (!string.IsNullOrEmpty(modelHelper.sourcePath) && !string.IsNullOrEmpty(modelHelper.sourceFilename))
		{
			sourcePath = modelHelper.sourcePath;
			sourceFilename = modelHelper.sourceFilename;
			return true;
		}

		// Model came from a world file's inline/<include> definition rather than
		// Main.LoadModel(); fall back to the same resource lookup used for <include> resolution.
		return Main.Instance.TryGetModelResourcePath(modelHelper.modelNameInPath, out sourcePath, out sourceFilename);
	}

	private static void ChangeColliderObjectLayer(Transform target, in string layerName)
	{
		foreach (var collider in target.GetComponentsInChildren<Collider>())
		{
			collider.gameObject.layer = LayerMask.NameToLayer(layerName);
		}
	}

	private void DiscardSelectedModel()
	{
		if (_targetObject != null)
		{
			Main.SuppressPhysicsDebugContacts("discarding a staged model");
			if (_targetObject.CompareTag(TagNames.Model))
			{
				Main.SafeDestroyModelRoot(_targetObject);
			}
			else
			{
				Destroy(_targetObject.gameObject);
			}
			_targetObject = null;
		}
		_rootArticulationBody = null;
	}

	private void BlockSelfRaycast()
	{
		if (_targetObject.CompareTag(TagNames.Road) || _targetObject.CompareTag(TagNames.Props))
		{
			foreach (var col in _targetObject.GetComponentsInChildren<Collider>())
				col.enabled = false;
		}
		else
		{
			ChangeColliderObjectLayer(_targetObject, "Ignore Raycast");
		}
	}

	private void UnblockSelfRaycast()
	{
		if (_targetObject.CompareTag(TagNames.Road) || _targetObject.CompareTag(TagNames.Props))
		{
			foreach (var col in _targetObject.GetComponentsInChildren<Collider>())
				col.enabled = true;
		}
		else
		{
			ChangeColliderObjectLayer(_targetObject, "Default");
		}
	}

	public void SetModelForDeploy(in Transform targetTransform)
	{
		DiscardSelectedModel();

		_targetObject = targetTransform;

		// Before BlockSelfRaycast(): it disables the colliders of Road/Props, and a disabled collider has empty bounds.
		CaptureDeployExtent();

		BlockSelfRaycast();

		_rootArticulationBody = _targetObject.GetComponentInChildren<ArticulationBody>();
		if (_rootArticulationBody != null)
		{
			if (_rootArticulationBody.isRoot)
			{
				_rootArticulationBody.immovable = true;
			}
			else
			{
				_rootArticulationBody = null;
			}
		}

		_rootRigidbody = (_rootArticulationBody == null) ? _targetObject.GetComponentInChildren<Rigidbody>() : null;
		if (_rootRigidbody != null)
		{
			_rootRigidbody.isKinematic = true;
		}
	}

	private void CaptureDeployExtent()
	{
		#region Workaround code for Wrong TerrainHeight issue
		var terrain = _targetObject.GetComponentInChildren<Terrain>();
		if (terrain != null)
		{
			var terrainSize = terrain.terrainData.size;
			terrain.terrainData.size = terrainSize;
		}
		#endregion

		Physics.SyncTransforms();

		_deployBaseRotation = _targetObject.rotation;
		_deployExtentPoints.Clear();

		var pivot = _targetObject.position;

		foreach (var renderer in _targetObject.GetComponentsInChildren<Renderer>())
		{
			AddBoundsCorners(renderer.bounds, pivot);
		}

		// Collision shapes can reach below the visual meshes; sensor volumes (triggers) do not touch the ground.
		foreach (var collider in _targetObject.GetComponentsInChildren<Collider>())
		{
			if (collider.enabled && !collider.isTrigger)
			{
				AddBoundsCorners(collider.bounds, pivot);
			}
		}
	}

	private void AddBoundsCorners(in Bounds bounds, in Vector3 pivot)
	{
		if (bounds.size == Vector3.zero)
		{
			return;
		}

		var min = bounds.min - pivot;
		var max = bounds.max - pivot;
		for (var i = 0; i < 8; i++)
		{
			_deployExtentPoints.Add(new Vector3(
				((i & 1) == 0) ? min.x : max.x,
				((i & 2) == 0) ? min.y : max.y,
				((i & 4) == 0) ? min.z : max.z));
		}
	}

	/// <returns>Pivot offset from the surface point that keeps the lowest extent DeployOffsetMargin above the surface.</returns>
	private Vector3 GetDeployOffset(in Quaternion rotation, in Vector3 up)
	{
		var delta = rotation * Quaternion.Inverse(_deployBaseRotation);
		var depthBelowPivot = float.NegativeInfinity;
		foreach (var point in _deployExtentPoints)
		{
			depthBelowPivot = Mathf.Max(depthBelowPivot, -Vector3.Dot(up, delta * point));
		}

		if (float.IsNegativeInfinity(depthBelowPivot))
		{
			depthBelowPivot = 0f;
		}

		return up * (DeployOffsetMargin + depthBelowPivot);
	}

	private bool GetPointAndNormalOnClick(out Vector3 point, out Vector3 normal)
	{
		var ray = Camera.main.ScreenPointToRay(Mouse.current.position.ReadValue());
		var layerMask = ~(LayerMask.GetMask(LayerNames.IgnoreRaycast)
						| LayerMask.GetMask(LayerNames.TransparentFX)
						| LayerMask.GetMask(LayerNames.UI)
						| LayerMask.GetMask(LayerNames.Water));
		var hits = Physics.RaycastAll(ray, _maxRayDistance, layerMask);
		System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
		foreach (var hit in hits)
		{
			if (_targetObject != null && hit.transform.IsChildOf(_targetObject))
				continue;

			point = hit.point;
			normal = hit.normal;
			return true;
		}

		point = Vector3.negativeInfinity;
		normal = Vector3.negativeInfinity;
		return false;
	}

	private void SetInitPose()
	{
		var modelHelper = _targetObject.GetComponent<SDFormat.Helper.Model>();
		if (modelHelper != null)
		{
			// MoveImportedObject() already lifted the model by the deploy offset.
			modelHelper.SetPose(_targetObject.localPosition, _targetObject.localRotation);
		}
	}

	private void CompleteDeployment()
	{
		if (_rootArticulationBody != null)
		{
			_rootArticulationBody.immovable = false;
		}

		if (_rootRigidbody != null)
		{
			var modelHelper = _targetObject?.GetComponent<SDFormat.Helper.Model>();
			if (modelHelper == null || !modelHelper.isStatic)
			{
				_rootRigidbody.isKinematic = false;
			}
			_rootRigidbody = null;
		}

		SetInitPose();

		UnblockSelfRaycast();

		foreach (var helper in _targetObject.GetComponentsInChildren<SDFormat.Helper.Base>())
		{
			helper.Reset();
		}

		foreach (var plugin in _targetObject.GetComponentsInChildren<CLOiSimPlugin>())
		{
			plugin.Reset();
		}

		_targetObject = null;
		_rootArticulationBody = null;
	}

	private void MoveImportedObject()
	{
		if (GetPointAndNormalOnClick(out var point, out var normal))
		{
			if (_rootArticulationBody != null)
			{
				// Tilt from the rotation at deploy start; composing with the current rotation would keep turning every frame on a slope.
				var bodyRotation = Quaternion.FromToRotation(Vector3.up, normal) * _deployBaseRotation;
				var bodyPosition = point + GetDeployOffset(bodyRotation, normal);
				if (_targetObject.position != bodyPosition || _targetObject.rotation != bodyRotation)
				{
					_rootArticulationBody.Sleep();
					_rootArticulationBody.TeleportRoot(bodyPosition, bodyRotation);
				}
			}
			else
			{
				_targetObject.position = point + GetDeployOffset(_targetObject.rotation, Vector3.up);
			}
		}
	}

	private void HandlingImportedObject()
	{
		if (Mouse.current.leftButton.wasReleasedThisFrame)
		{
			CompleteDeployment();
		}
		else if (Keyboard.current[Key.Escape].wasReleasedThisFrame)
		{
			DiscardSelectedModel();
		}
		else
		{
			MoveImportedObject();
		}
	}

	void LateUpdate()
	{
		if (_targetObject != null)
		{
			HandlingImportedObject();
		}
		else
		{
			// close 'Add model' list Panel
			if (Keyboard.current[Key.Escape].wasReleasedThisFrame)
			{
				_modelList.SetActive(false);
				Main.CameraControl.BlockMouseWheelControl(false);
			}
		}

		var ctrlPressed = Keyboard.current[Key.LeftCtrl].isPressed || Keyboard.current[Key.RightCtrl].isPressed;
		if (ctrlPressed)
		{
			if (Keyboard.current[Key.C].wasPressedThisFrame)
			{
				Main.Gizmos.GetSelectedTargets(out var objectListForCopy);

				if (objectListForCopy.Count > 1)
				{
					Main.UIController?.SetWarningMessage("Multiple Object is selected. Only single object can be copied.");
				}
				else if (objectListForCopy.Count == 1)
				{
					_targetObjectForCopy = objectListForCopy[0];
					Main.Gizmos.ClearTargets();
					Main.UIController?.SetInfoMessage($"Copied: {_targetObjectForCopy.name}");
				}
				else
				{
					Main.UIController?.SetWarningMessage("No object selected to copy.");
				}
			}
			else if (Keyboard.current[Key.V].wasPressedThisFrame)
			{
				if (_targetObjectForCopy != null && !Main.IsQuarantined(_targetObjectForCopy))
				{
					var modelHelper = _targetObjectForCopy.GetComponent<SDFormat.Helper.Model>();
					if (modelHelper != null && TryResolveModelSource(modelHelper, out var sourcePath, out var sourceFilename))
					{
						// Live SDF models (devices, plugins, sensors) must go through the SDF
						// parse-import-implement pipeline again; a raw Instantiate() copies
						// already-initialized components without re-running their setup
						// (e.g. Camera/Lidar parameters, plugin parameters, device ports),
						// which crashes or collides with the original's registered ports.
						StartCoroutine(Main.Instance.LoadModel(sourcePath, sourceFilename, _targetObjectForCopy.name));
					}
					else
					{
						var instantiatedObject = Instantiate(_targetObjectForCopy, _targetObjectForCopy.root, true);
						instantiatedObject.name = $"{_targetObjectForCopy.name}_clone_{instantiatedObject.GetEntityId()}";

						if (_targetObjectForCopy.CompareTag(TagNames.Road))
						{
							var loftRoadOriginal = _targetObjectForCopy.GetComponent<Unity.Splines.LoftRoadGenerator>();
							var loftRoadNew = instantiatedObject.GetComponent<Unity.Splines.LoftRoadGenerator>();
							loftRoadNew.SdfMaterial = loftRoadOriginal.SdfMaterial;
						}

						SetModelForDeploy(instantiatedObject);

						var segmentationTag = instantiatedObject.GetComponentInChildren<Segmentation.Tag>();
						segmentationTag?.Refresh();
						Main.SegmentationManager.UpdateTags();
					}
				}
				else
				{
					Main.UIController?.SetWarningMessage("No object to paste. Select an object and use Ctrl+C first.");
				}
			}
		}
	}
}
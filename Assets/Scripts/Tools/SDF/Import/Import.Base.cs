/*
 * Copyright (c) 2021 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */
using System.Collections.Generic;
using System.Collections;
using System;
using UE = UnityEngine;

namespace SDFormat
{
	namespace Import
	{
		public partial class Base
		{
			private Dictionary<Joint, object> _jointObjectList = new();
			private readonly HashSet<(object model, string link)> _jointParents = new();
			private float _sceneMaxStepSize;
			private readonly List<(UE.GameObject target, OdeContact contact)> _pendingContacts = new();
			private Dictionary<Plugin, object> _pluginObjectList = new();
			private Dictionary<Gripper, object> _gripperObjectList = new();
			private readonly Dictionary<UE.ArticulationBody, UE.Transform> _islandCandidates = new();

			private static void UpdateEnvironmentIfNeeded(in object targetObject)
			{
				if (targetObject is not UE.GameObject gameObject)
				{
					return;
				}

				if (gameObject.GetComponentsInChildren<UE.Light>(true).Length <= 0)
				{
					return;
				}

				UE.DynamicGI.UpdateEnvironment();
			}

			private IEnumerator ImportVisuals(IReadOnlyList<Visual> items, object parentObject)
			{
				foreach (var item in items)
				{
					var createdObject = ImportVisual(item, parentObject);

					yield return ImportGeometry(item.Geom, createdObject);

					AfterImportVisual(item, createdObject);

					ImportMaterial(item.MaterialInfo, createdObject);

					StorePlugins(item.Plugins, createdObject);
				}
			}

			private IEnumerator ImportCollisions(IReadOnlyList<Collision> items, object parentObject)
			{
				foreach (var item in items)
				{
					var createdObject = ImportCollision(item, parentObject);

					yield return ImportGeometry(item.Geom, createdObject);

					yield return AfterImportCollision(item, createdObject);
					if (createdObject is UE.GameObject target && item.SurfaceInfo?.ContactInfo?.OdeParams is OdeContact ode)
						_pendingContacts.Add((target, ode));
				}
			}

			// Articulation activation can recreate native shapes. Apply overrides only after SpecifyPose.
			private void ApplyPendingContacts()
			{
				foreach (var (target, contact) in _pendingContacts)
				{
					if (target != null)
						Implement.Collision.ApplyCompliantContact(target, contact);
				}
				_pendingContacts.Clear();
			}

			private void ImportSensors(IReadOnlyList<Sensor> items, in object parentObject)
			{
				foreach (var item in items)
				{
					var createdObject = ImportSensor(item, parentObject);
					StorePlugins(item.Plugins, createdObject);
				}
			}

			protected IEnumerator ImportLinks(IReadOnlyList<Link> items, object parentObject)
			{
				foreach (var item in items)
				{
					var createdObject = ImportLink(item, parentObject);

					yield return ImportVisuals(item.Visuals, createdObject);

					yield return ImportCollisions(item.Collisions, createdObject);

					ImportSensors(item.Sensors, createdObject);

					ImportLights(item.Lights, createdObject);

					AfterImportLink(item, createdObject);
				}
			}

			protected void StorePlugins(IReadOnlyList<Plugin> items, object parentObject)
			{
				// Plugin should be handled after all links of model are loaded due to articulation body.
				foreach (var item in items)
				{
					_pluginObjectList.Add(item, parentObject);
				}
			}

			protected void StoreGrippers(IReadOnlyList<Gripper> items, object parentObject)
			{
				// Grippers should be handled after all links of model are loaded.
				foreach (var item in items)
				{
					_gripperObjectList.Add(item, parentObject);
				}
			}

			protected void StoreJoints(IReadOnlyList<Joint> items, in object parentObject)
			{
				// Joints should be handled after all links of model are loaded due to articulation body.
				foreach (var item in items)
				{
					_jointObjectList.Add(item, parentObject);
					_jointParents.Add((parentObject, item.ParentName));
				}
			}

			protected bool IsJointParent(object model, string link) => _jointParents.Contains((model, link));

			protected void RegisterIslandCandidate(UE.Transform parentLink, UE.ArticulationBody child)
			{
				_islandCandidates[child] = parentLink;
			}

			protected IEnumerator ImportModels(IReadOnlyList<Model> items, object parentObject = null)
			{
				foreach (var item in items)
				{
					yield return ImportModel(item, parentObject);
				}
			}

			protected void ImportActors(IReadOnlyList<Actor> items)
			{
				foreach (var item in items)
				{
					try
					{
						var createdObject = ImportActor(item);
						StorePlugins(item.Plugins, createdObject);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import actor '{item.Name}', skipping it: {e}");
					}
				}
			}

			protected void ImportLights(IReadOnlyList<Light> items, in object parentObject)
			{
				foreach (var item in items)
				{
					ImportLight(item, parentObject);
				}
			}

			// Lists every mesh file the import will load, in import order
			// (per link: visuals then collisions; nested models after the links), for parallel pre-parsing.
			private static void CollectMeshReferences(Geometry geometry, List<(string uri, string subMesh)> result)
			{
				if (geometry != null && geometry.Type == GeometryType.Mesh && geometry.MeshShape != null)
				{
					result.Add((geometry.MeshShape.Uri, geometry.MeshShape.Submesh));
				}
			}

			private static void CollectMeshReferences(Model model, List<(string uri, string subMesh)> result)
			{
				if (model == null)
				{
					return;
				}

				foreach (var link in model.Links)
				{
					foreach (var visual in link.Visuals)
					{
						CollectMeshReferences(visual.Geom, result);
					}

					foreach (var collision in link.Collisions)
					{
						CollectMeshReferences(collision.Geom, result);
					}
				}

				foreach (var nestedModel in model.Models)
				{
					CollectMeshReferences(nestedModel, result);
				}
			}

			public IEnumerator Start(World world)
			{
				var meshes = new List<(string uri, string subMesh)>();
				foreach (var model in world.Models)
				{
					CollectMeshReferences(model, meshes);
				}

				LoadFrameBudget.TakeDiagReport();
				var loadWatch = System.Diagnostics.Stopwatch.StartNew();
				var startFrame = UE.Time.frameCount;
				MeshLoader.BeginPrefetch(meshes);
				LoadLog.BeginCapture();
				try
				{
					yield return LoadFrameBudget.RunInline(StartWorld(world));
				}
				finally
				{
					MeshLoader.EndPrefetch();
					LoadLog.EndCapture(world.Name);
					UE.Debug.Log($"[LoadTime] world '{world.Name}': {loadWatch.Elapsed.TotalSeconds:F2}s over {UE.Time.frameCount - startFrame} frames | {LoadFrameBudget.TakeDiagReport()}");
				}
			}

			public IEnumerator Start(Model model, Action<object> onCreatedRoot = null)
			{
				var meshes = new List<(string uri, string subMesh)>();
				CollectMeshReferences(model, meshes);

				LoadFrameBudget.TakeDiagReport();
				var loadWatch = System.Diagnostics.Stopwatch.StartNew();
				var startFrame = UE.Time.frameCount;
				MeshLoader.BeginPrefetch(meshes);
				LoadLog.BeginCapture();
				try
				{
					yield return LoadFrameBudget.RunInline(StartModel(model, onCreatedRoot));
				}
				finally
				{
					MeshLoader.EndPrefetch();
					LoadLog.EndCapture(model.Name);
					UE.Debug.Log($"[LoadTime] model '{model.Name}': {loadWatch.Elapsed.TotalSeconds:F2}s over {UE.Time.frameCount - startFrame} frames | {LoadFrameBudget.TakeDiagReport()}");
				}
			}

			private IEnumerator StartWorld(World world)
			{
				_jointObjectList.Clear();
				_jointParents.Clear();
				_pluginObjectList.Clear();
				_gripperObjectList.Clear();
				_islandCandidates.Clear();
				_pendingContacts.Clear();
				Helper.DetachedIslandUtil.ClearDetachedSubtrees();

				var worldObject = ImportWorld(world);

				yield return ImportModels(world.Models);

				foreach (var jointObject in _jointObjectList)
				{
					try
					{
						ImportJoint(jointObject.Key, jointObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import joint '{jointObject.Key.Name}', skipping it: {e}");
					}
				}

				foreach (var gripperObject in _gripperObjectList)
				{
					try
					{
						ImportGripper(gripperObject.Key, gripperObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import gripper '{gripperObject.Key.Name}', skipping it: {e}");
					}
				}

				StorePlugins(world.Plugins, worldObject);

				ImportActors(world.Actors);
				yield return null;

				worldObject?.SpecifyPose(islandCandidates: _islandCandidates);
				ApplyPendingContacts();
				if (worldObject is UE.GameObject root)
				{
					_sceneMaxStepSize = Loader.ApplyWorldStep(world, root);
					Physx5Plugin.ApplyAutoIterations(root, _sceneMaxStepSize);
				}
				UpdateEnvironmentIfNeeded(worldObject);

				foreach (var pluginObject in _pluginObjectList)
				{
					try
					{
						ImportPlugin(pluginObject.Key, pluginObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import plugin '{pluginObject.Key.Name}', skipping it: {e}");
					}
				}
			}

			private IEnumerator StartModel(Model model, Action<object> onCreatedRoot)
			{
				_jointObjectList.Clear();
				_jointParents.Clear();
				_pluginObjectList.Clear();
				_gripperObjectList.Clear();
				_islandCandidates.Clear();
				_pendingContacts.Clear();
				// Adding a model must preserve detached islands owned by other live models.
				object modelObject = null;
				yield return ImportModel(model, onCreatedRoot: obj => modelObject = obj);

				foreach (var jointObject in _jointObjectList)
				{
					try
					{
						ImportJoint(jointObject.Key, jointObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import joint '{jointObject.Key.Name}', skipping it: {e}");
					}
				}

				foreach (var gripperObject in _gripperObjectList)
				{
					try
					{
						ImportGripper(gripperObject.Key, gripperObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import gripper '{gripperObject.Key.Name}', skipping it: {e}");
					}
				}

				modelObject?.SpecifyPose(islandCandidates: _islandCandidates);
				ApplyPendingContacts();
				if (modelObject is UE.GameObject root)
					Physx5Plugin.ApplyAutoIterations(root, _sceneMaxStepSize);
				UpdateEnvironmentIfNeeded(modelObject);

				foreach (var pluginObject in _pluginObjectList)
				{
					try
					{
						ImportPlugin(pluginObject.Key, pluginObject.Value);
					}
					catch (Exception e)
					{
						UE.Debug.LogError($"Failed to import plugin '{pluginObject.Key.Name}', skipping it: {e}");
					}
				}

				onCreatedRoot?.Invoke(modelObject);
			}
		}
	}
}

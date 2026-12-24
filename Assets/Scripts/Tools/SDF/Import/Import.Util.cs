/*
 * Copyright (c) 2024 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections.Generic;
using System.Linq;
using UE = UnityEngine;

namespace SDFormat
{
	using Implement;

	namespace Import
	{
		public static class Util
		{
			public static void SetChild(this UE.GameObject parent, in UE.GameObject child)
			{
				child.transform.position = UE.Vector3.zero;
				child.transform.rotation = UE.Quaternion.identity;

				var targetParentTransform = (parent == null) ? Main.WorldRoot.transform : parent.transform;
				child.transform.SetParent(targetParentTransform, false);

				child.transform.localScale = UE.Vector3.one;
				child.transform.localPosition = UE.Vector3.zero;
				child.transform.localRotation = UE.Quaternion.identity;
			}

			private static UE.Transform FindRootParentModel(Helper.Base targetBaseHelper)
			{
				if (targetBaseHelper == null)
					return null;

				if (targetBaseHelper.RootModel == null)
				{
					// No enclosing Model (e.g. a top-level Actor parented directly
					// under WorldRoot) — treat the immediate parent as the root so
					// SpecifyPoseAbsolute applies no offset correction.
					return targetBaseHelper.transform.parent;
				}

				var foundRootModelTransform = targetBaseHelper.RootModel.transform;

				UE.Transform FindParent<T>(UE.Transform start, Func<T, bool> condition) where T : UE.Component
				{
					for (var parent = start.parent; parent != null; parent = parent.parent)
					{
						var comp = parent.GetComponent<T>();
						if (comp != null && condition(comp))
							return comp.transform;
					}
					return null;
				}

				switch (targetBaseHelper)
				{
					case Helper.Model modelHelper:
						{
							var result = FindParent<Helper.Model>(
								modelHelper.transform,
								m => !m.isNested
							);
							if (result != null)
								foundRootModelTransform = result;
							break;
						}

					case Helper.Link linkHelper:
						{
							var result = FindParent<Helper.Link>(
								linkHelper.transform,
								l => l.Model.isNested
							);
							if (result != null)
								foundRootModelTransform = result;
							break;
						}

					default:
						{
							var result = FindParent<Helper.Link>(
								targetBaseHelper.transform,
								_ => true
							);
							if (result != null)
								foundRootModelTransform = result;
							break;
						}
				}

				return foundRootModelTransform;
			}

			private static void SpecifyPoseAbsolute(in Helper.Base baseHelper, ref UE.Vector3 localPosition, ref UE.Quaternion localRotation)
			{
				var parentObject = baseHelper.transform.parent;

				var rootModelTransform = FindRootParentModel(baseHelper);
				// UE.Debug.Log($"SpecifyPose {baseHelper.name}: non relative_to baseHelper: {localRotation.eulerAngles.ToString("F5")} rootModelTransform: {rootModelTransform.name}");
				// UE.Debug.LogWarning($"SpecifyPose {baseHelper.name}: {rootModelTransform.localRotation.eulerAngles.ToString("F6")} * {parentObject.localRotation.eulerAngles.ToString("F6")} * {localRotation.eulerAngles.ToString("F6")}");
				// UE.Debug.LogWarning($"SpecifyPose {baseHelper.name}: rootModelTransform == {rootModelTransform.name} <-> {parentObject.name}");

				// For elements directly inside a nested model, poses are relative
				// to that model — no root model offset adjustment needed.
				var parentModelHelper = parentObject?.GetComponent<Helper.Model>();
				if (parentModelHelper != null && parentModelHelper.isNested)
				{
					rootModelTransform = parentObject;
				}

				var rotationOffset = rootModelTransform.Equals(parentObject) ? UE.Quaternion.identity : parentObject.localRotation;
				var positionOffset = rootModelTransform.Equals(parentObject) ? UE.Vector3.zero : (parentObject.position - rootModelTransform.position);
				positionOffset = UE.Quaternion.Inverse(rootModelTransform.localRotation) * positionOffset;

				localPosition = localPosition - positionOffset;
				localRotation = rotationOffset * localRotation;
			}

			private static void SpecifyPoseRelative(in Helper.Base baseHelper, in Helper.Base targetBaseHelper, ref UE.Vector3 localPosition, ref UE.Quaternion localRotation)
			{
				if (baseHelper == null || targetBaseHelper == null)
				{
					UE.Debug.LogWarning($"SpecifyPoseRelative(): baseHelper: {baseHelper.name} or targetBaseHelper: {targetBaseHelper.name} is null");
					return;
				}

				var parentObject = baseHelper.transform.parent;

				var relativeObject = targetBaseHelper.transform;

				// UE.Debug.Log($"SpecifyPose {relativeObject.name}: ImportLink: => parent {parentObject.name}, {parentObject.localPosition.ToString("F9")}, {parentObject.position.ToString("F9")}");
				// UE.Debug.Log($"SpecifyPose {relativeObject.name}: ImportLink: => parent {parentObject.name}, {parentObject.localRotation.eulerAngles.ToString("F9")}, {parentObject.rotation.eulerAngles.ToString("F9")}");
				// UE.Debug.Log($"SpecifyPose {relativeObject.name}: ImportLink: => relative_to {relativeObject.name}, {relativeObject.localPosition.ToString("F9")}, {relativeObject.position.ToString("F9")}");
				// UE.Debug.Log($"SpecifyPose {relativeObject.name}: ImportLink: => relative_to {relativeObject.name}, {relativeObject.localRotation.eulerAngles.ToString("F9")}, {relativeObject.rotation.eulerAngles.ToString("F9")}");

				if (!relativeObject.Equals(parentObject))
				{
					// localPosition is expressed in relativeObject's local frame.
					// Transform it into parentObject's local frame:
					//   worldPos = relativeObject.rotation * localPosition + relativeObject.position
					//   localPos_in_parent = Inverse(parentObject.rotation) * (worldPos - parentObject.position)
					var worldPos = relativeObject.rotation * localPosition + relativeObject.position;
					localPosition = UE.Quaternion.Inverse(parentObject.rotation) * (worldPos - parentObject.position);
					localRotation = UE.Quaternion.Inverse(parentObject.rotation) * relativeObject.rotation * localRotation;
					UE.Debug.LogWarning($"SpecifyPoseRelative(): relativeObject: {relativeObject.name} is not the same as parentObject: {parentObject.name}, applying relative pose transformation");
				}
			}

			private static Helper.Base FindRelativeObjectInNestedModelScope(UE.Transform startTransform, string poseRelativeTo)
			{
				var nestedModel = startTransform?.GetComponentsInParent<Helper.Model>()
					.FirstOrDefault(model => model != null && model.isNested);

				if (nestedModel == null)
				{
					return null;
				}

				return nestedModel.GetComponentsInChildren<Helper.Base>()
					.FirstOrDefault(helper => helper != null && helper.name.Equals(poseRelativeTo));
			}

			private static Helper.Model FindRootModelInScope(UE.Transform startTransform)
			{
				return startTransform?.GetComponentsInParent<Helper.Model>().LastOrDefault();
			}

			public static Helper.Base FindPoseRelativeObject(UE.Transform startTransform, string poseRelativeTo)
			{
				if (startTransform == null || string.IsNullOrEmpty(poseRelativeTo))
				{
					return null;
				}

				if (poseRelativeTo.Contains("::"))
				{
					var scopedRelativeTransform = startTransform.FindTransformByName(poseRelativeTo);
					return scopedRelativeTransform?.GetComponent<Helper.Base>();
				}

				Helper.Base relativeObjectBaseHelper = null;

				var ancestor = startTransform;
				while (ancestor != null && relativeObjectBaseHelper == null)
				{
					if (ancestor.name.Equals(poseRelativeTo))
					{
						relativeObjectBaseHelper = ancestor.GetComponent<Helper.Base>();
					}
					else
					{
						var found = ancestor.Find(poseRelativeTo);
						if (found != null)
						{
							relativeObjectBaseHelper = found.GetComponent<Helper.Base>();
						}
					}

					ancestor = ancestor.parent;
				}

				relativeObjectBaseHelper ??= FindRelativeObjectInNestedModelScope(startTransform, poseRelativeTo);
				relativeObjectBaseHelper ??= FindRootModelInScope(startTransform)?.GetComponentsInChildren<Helper.Base>()
					.FirstOrDefault(helper => helper != null && helper.name.Equals(poseRelativeTo));

				return relativeObjectBaseHelper;
			}

			private static UE.ArticulationBody FindParentArticulationBody(UE.ArticulationBody body)
			{
				return body.transform.parent?.GetComponentInParent<UE.ArticulationBody>();
			}

			private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

			private static bool IsFinite(UE.Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

			private static bool IsFinite(UE.Quaternion q) =>
				IsFinite(q.x) && IsFinite(q.y) && IsFinite(q.z) && IsFinite(q.w);

			/// <summary>
			/// Validate that an ArticulationBody's world/local transform and inertia are
			/// finite before enabling it. Enabling an AB whose pose contains NaN/Inf builds
			/// a degenerate PhysX articulation that SIGSEGVs natively inside set_enabled
			/// (uncatchable by managed try/catch). Returns false so the caller can skip the
			/// enable and keep the rest of the model alive instead of crashing the process.
			/// </summary>
			private static bool IsArticulationTransformValid(UE.ArticulationBody body)
			{
				var t = body.transform;
				return IsFinite(t.position) && IsFinite(t.rotation) &&
					IsFinite(t.localPosition) && IsFinite(t.localRotation) &&
					IsFinite(t.lossyScale) &&
					IsFinite(body.anchorPosition) && IsFinite(body.anchorRotation) &&
					IsFinite(body.parentAnchorPosition) && IsFinite(body.parentAnchorRotation) &&
					(body.automaticInertiaTensor || IsFinite(body.inertiaTensor));
			}

			private static void UpdateParentAnchor(UE.ArticulationBody body, UE.ArticulationBody parentBody)
			{
				var anchorWorldPosition = body.transform.TransformPoint(body.anchorPosition);
				var anchorWorldRotation = body.transform.rotation * body.anchorRotation;

				body.matchAnchors = false;
				body.parentAnchorPosition = parentBody.transform.InverseTransformPoint(anchorWorldPosition);
				body.parentAnchorRotation = UE.Quaternion.Inverse(parentBody.transform.rotation) * anchorWorldRotation;
			}

			private const int MaxArticulationIslandSize = 64;

			public static List<UE.ArticulationBody> SelectIslandSplits(
				UE.ArticulationBody[] bodies, HashSet<UE.ArticulationBody> candidates)
			{
				var cuts = new List<UE.ArticulationBody>();
				if (bodies.Length <= MaxArticulationIslandSize || candidates.Count == 0)
				{
					return cuts;
				}

				// GetComponentsInChildren visits parents before children, including through model frames.
				var parents = bodies.ToDictionary(body => body, FindParentArticulationBody);
				var sizes = bodies.ToDictionary(body => body, body => 1);
				for (var i = bodies.Length - 1; i >= 0; i--)
				{
					var parent = parents[bodies[i]];
					if (parent != null)
						sizes[parent] += sizes[bodies[i]];
				}

				// Only oversized components need structural comparisons.
				var depths = new Dictionary<UE.ArticulationBody, int>();
				foreach (var body in bodies)
				{
					var parent = parents[body];
					if (parent == null)
					{
						if (sizes[body] > MaxArticulationIslandSize)
							depths.Add(body, 0);
					}
					else if (depths.TryGetValue(parent, out var depth))
						depths.Add(body, depth + 1);
				}
				if (depths.Count == 0)
					return cuts;

				var shapes = new Dictionary<UE.ArticulationBody, int>();
				var shapeIds = new Dictionary<string, int>();
				var oversized = bodies.Where(depths.ContainsKey).ToList();
				var children = oversized.ToLookup(body => parents[body]);
				for (var i = oversized.Count - 1; i >= 0; i--)
				{
					var body = oversized[i];
					var branches = children[body].Select(child => shapes[child]).OrderBy(id => id);
					var key = $"{body.jointType}:{candidates.Contains(body)}({string.Join(",", branches)})";
					if (!shapeIds.TryGetValue(key, out var id))
					{
						id = shapeIds.Count;
						shapeIds.Add(key, id);
					}
					shapes[body] = id;
				}

				foreach (var root in children[null])
				{
					var available = oversized.Where(body => body != root && candidates.Contains(body) &&
						body.jointType == UE.ArticulationJointType.FixedJoint &&
						body.transform.IsChildOf(root.transform)).ToList();
					var start = cuts.Count;
					while (sizes[root] > MaxArticulationIslandSize)
					{
						// Fit nested branches first. Prefer the smallest matching group that frees enough space.
						var scope = available.Where(body => sizes[body] > MaxArticulationIslandSize)
							.OrderByDescending(body => depths[body]).FirstOrDefault() ?? root;
						var excess = sizes[scope] - MaxArticulationIslandSize;
						var group = available.Where(body => body != scope && body.transform.IsChildOf(scope.transform))
							.GroupBy(body => (depths[body], shapes[body]))
							.Select(items => new { Items = items, Size = items.Sum(body => sizes[body]) })
							.OrderBy(items => items.Size < excess)
							.ThenBy(items => items.Size >= excess ? items.Size : -items.Size)
							.FirstOrDefault();
						if (group == null)
						{
							// No fixed boundary can make this root valid. Leave it intact for the activation guard.
							cuts.RemoveRange(start, cuts.Count - start);
							break;
						}
						foreach (var cut in group.Items)
						{
							cuts.Add(cut);
							available.RemoveAll(body => body.transform.IsChildOf(cut.transform));
							for (var parent = parents[cut]; parent != null; parent = parents[parent])
							{
								sizes[parent] -= sizes[cut];
							}
						}
					}
				}
				return cuts;
			}

			public static void SpecifyPose(this object targetObject,
				IReadOnlyList<(UE.Transform parentLink, UE.Transform childRoot, string rootModelName)> pendingIslandSplits = null,
				IReadOnlyDictionary<UE.ArticulationBody, UE.Transform> islandCandidates = null)
			{
				var rootObject = targetObject as UE.GameObject;

				var articulationBodies = rootObject.GetComponentsInChildren<UE.ArticulationBody>();

				// Keep the original body list so detached islands are enabled too.
				foreach (var body in articulationBodies)
				{
					body.enabled = false;
				}

				ApplyPoses(rootObject);
				ConfigureSelfCollision(rootObject);
				if (islandCandidates != null && islandCandidates.Count > 0)
					pendingIslandSplits = PlanIslandSplits(articulationBodies, islandCandidates);
				SplitArticulationIslands(rootObject, pendingIslandSplits);
				var islandSizes = UpdateAnchorsAndCountIslands(articulationBodies);
				ValidateAndEnableArticulations(articulationBodies, islandSizes);

				// PhysX 5 collision groups require enabled bodies.
				if (pendingIslandSplits != null)
				{
					foreach (var (parentLink, childRoot, _) in pendingIslandSplits)
						ShareIslandCollisionGroup(parentLink, childRoot);
				}
				RefreshImportedComponents(rootObject, pendingIslandSplits);
			}

			private static void ApplyPoses(UE.GameObject rootObject)
			{
				foreach (var baseHelper in rootObject.GetComponentsInChildren<Helper.Base>())
				{
					var pose = baseHelper?.Pose;
					if (pose == null)
					{
						continue;
					}

					var (localPosition, localRotation) = pose.Value.ToUnity();

					var poseRelativeTo = baseHelper?.PoseRelativeTo;
					if (string.IsNullOrEmpty(poseRelativeTo))
					{
						SpecifyPoseAbsolute(baseHelper, ref localPosition, ref localRotation);
					}
					else
					{
						// Keep create-time parent selection and pose-time relative_to resolution
						// on the same search rules to avoid frame mismatches for nested models.
						var relativeObjectBaseHelper = FindPoseRelativeObject(baseHelper.transform.parent, poseRelativeTo);

						if (relativeObjectBaseHelper != null)
						{
							SpecifyPoseRelative(baseHelper, relativeObjectBaseHelper, ref localPosition, ref localRotation);
						}
						else
						{
							UE.Debug.LogWarning($"{baseHelper.name}: AdjustPose: relative_to: {poseRelativeTo} NOT FOUND !!!!!!");
						}
					}

					baseHelper.SetPose(localPosition, localRotation);
					baseHelper.ResetPose();
				}
			}

			private static void ConfigureSelfCollision(UE.GameObject rootObject)
			{
				// Every link's own colliders and its siblings' now exist (the whole
				// model has finished importing), so this is the first point where
				// self-collision can be correctly ignored across the whole hierarchy.
				foreach (var linkHelper in rootObject.GetComponentsInChildren<Helper.Link>())
				{
					if (!linkHelper.isSelfCollide)
					{
						linkHelper.IgnoreSelfCollision();
					}
				}

			}

			private static List<(UE.Transform, UE.Transform, string)> PlanIslandSplits(
				UE.ArticulationBody[] articulationBodies, IReadOnlyDictionary<UE.ArticulationBody, UE.Transform> islandCandidates)
			{
				var splits = SelectIslandSplits(articulationBodies, new(islandCandidates.Keys));
				// Resolve every model name before moving any nested branches.
				return splits.Select(body =>
				{
					var parent = islandCandidates[body];
					var model = parent.GetComponentsInParent<Helper.Model>().LastOrDefault();
					LoadLog.ForModel(parent, "ImportJoint",
						$"Splitting fixed joint at '{body.name}' to meet the {MaxArticulationIslandSize}-node limit; " +
						"the detached island follows its parent without reaction forces.", UE.LogType.Warning);
					return (parent, body.transform, model?.name);
				}).ToList();
			}

			private static void SplitArticulationIslands(UE.GameObject rootObject,
				IReadOnlyList<(UE.Transform parentLink, UE.Transform childRoot, string rootModelName)> pendingIslandSplits)
			{
				if (pendingIslandSplits != null)
				{
					foreach (var (parentLink, childRoot, rootModelName) in pendingIslandSplits)
					{
						var childArticulationBody = childRoot.GetComponent<UE.ArticulationBody>();
						if (childArticulationBody == null)
						{
							continue;
						}

						var worldRoot = Main.Instance != null ? Main.WorldRoot : null;
						var worldRootTransform = worldRoot != null ? worldRoot.transform : rootObject.transform.parent;
						var containerName = $"{rootModelName ?? "Unknown"}_DetachedIslands";
						var container = worldRootTransform != null
							? worldRootTransform.Find(containerName)?.gameObject
							: null;
						if (container == null)
						{
							container = new UE.GameObject(containerName);
							if (worldRootTransform != null)
							{
								container.transform.SetParent(worldRootTransform, false);
							}
						}

						// Resolve the owning model BEFORE reparenting: once the detached
						// subtree is moved under the World-level container it no longer
						// has a Helper.Model ancestor here, so a deferred lookup would
						// resolve to nothing. The nearest model (e.g. the left/right hand
						// model) is what JointControl's AddTargetJoint scopes by, which
						// keeps left/right joints unambiguous despite shared local names.
						var ownerModel = childRoot.GetComponentInParent<Helper.Model>();

						// Group each detached island under its owning model name instead of
						// dumping the raw link root straight into the shared container. Both
						// hands have a root link named "hand_base_link", so without this the
						// container would show two ambiguous "hand_base_link" entries.
						var containerChild = container;
						if (ownerModel != null && !string.IsNullOrEmpty(ownerModel.name))
						{
							var groupName = ownerModel.name;
							var group = container.transform.Find(groupName)?.gameObject;
							if (group == null)
							{
								group = new UE.GameObject(groupName);
								group.transform.SetParent(container.transform, false);
							}
							containerChild = group;
						}

						childRoot.SetParent(containerChild.transform, true);

						if (ownerModel != null)
						{
							Helper.DetachedIslandUtil.RegisterDetachedSubtree(ownerModel.transform, childRoot);
						}

						var offsetPos = UE.Quaternion.Inverse(parentLink.rotation) * (childRoot.position - parentLink.position);
						var offsetRot = UE.Quaternion.Inverse(parentLink.rotation) * childRoot.rotation;

						// The island root stays a dynamic body: the follower teleports it and copies the parent's
						// velocity every step, so contacts (e.g. a grasped object) see the hand moving with the arm.
						var follower = childRoot.gameObject.AddComponent<Helper.KinematicIslandFollower>();
						follower.Initialize(parentLink, offsetPos, offsetRot);
					}
				}
			}

			private static Dictionary<UE.ArticulationBody, int> UpdateAnchorsAndCountIslands(
				UE.ArticulationBody[] articulationBodies)
			{
				// Detaching a subtree preserves parent-first order but changes its root.
				var roots = new Dictionary<UE.ArticulationBody, UE.ArticulationBody>(articulationBodies.Length);
				var sizes = new Dictionary<UE.ArticulationBody, int>();
				foreach (var body in articulationBodies)
				{
					var parent = FindParentArticulationBody(body);
					var root = body;
					if (parent != null)
					{
						UpdateParentAnchor(body, parent);
						if (!roots.TryGetValue(parent, out root))
						{
							// A standalone import may start below an existing articulation.
							root = parent;
							while (FindParentArticulationBody(root) is UE.ArticulationBody ancestor)
								root = ancestor;
						}
					}
					else
					{
						var modelHelper = body.GetComponentInParent<Helper.Model>();
						if (modelHelper != null && modelHelper.isStatic)
						{
							body.immovable = true;
						}
					}
					roots.Add(body, root);
					sizes.TryGetValue(root, out var count);
					sizes[root] = count + 1;
				}
				return sizes;
			}

			private static void ValidateAndEnableArticulations(UE.ArticulationBody[] articulationBodies,
				Dictionary<UE.ArticulationBody, int> islandSizeByRoot)
			{
				// PhysX's reduced-coordinate articulation solver hard-caps a single
				// connected ArticulationBody hierarchy ("island") at 64 nodes. Unity only
				// reports this natively once enough bodies in the island are enabled
				// (a generic "hierarchy of articulations..." error with no indication of
				// which model/root is at fault). Count island sizes up front so a bad
				// import fails with a clear, actionable message instead.
				var blocked = new HashSet<UE.ArticulationBody>();
				foreach (var (root, count) in islandSizeByRoot)
				{
					if (count > MaxArticulationIslandSize)
					{
						blocked.UnionWith(root.GetComponentsInChildren<UE.ArticulationBody>());
						UE.Debug.LogError(
							$"[SpecifyPose] ArticulationBody island rooted at '{root.name}' has {count} nodes, " +
							$"exceeding Unity's {MaxArticulationIslandSize}-node PhysX articulation limit. " +
							"Island disabled. Add a fixed-joint boundary or reduce the link count.");
					}
				}

				// Optional breadcrumb: the last line logged before a native set_enabled
				// SIGSEGV identifies the offending body. Off by default (one line per body
				// per import); enable with CLOISIM_AB_DEBUG=1 if the crash recurs.
				var abDebug = CLOiSimEnv.IsSet(CLOiSimEnv.ArticulationDebug);

				foreach (var body in articulationBodies)
				{
					if (blocked.Contains(body))
					{
						continue;
					}
					// A NaN/Inf pose/inertia makes the native PhysX articulation build
					// SIGSEGV inside set_enabled — which managed try/catch cannot trap.
					// Skip the enable for that body (logging it) to keep the process alive.
					if (!IsArticulationTransformValid(body))
					{
						UE.Debug.LogError(
							$"[SpecifyPose] Skipping enable of '{body.name}': non-finite transform/inertia " +
							$"(pos={body.transform.position}, rot={body.transform.rotation.eulerAngles}, " +
							$"anchor={body.anchorPosition}, parentAnchor={body.parentAnchorPosition}). " +
							"This would crash the PhysX articulation build.");
						continue;
					}

					if (abDebug)
					{
						UE.Debug.Log($"[SpecifyPose] frame={UE.Time.frameCount} enabling AB '{body.name}' isRoot={body.isRoot} pos={body.transform.position:F4}");
					}

					body.enabled = true;
					body.ApplyJointVelocityLimit();
					body.ApplySolverIterations();

					if (body.isRoot)
					{
						body.TeleportRoot(body.transform.position, body.transform.rotation);
						body.Sleep();
					}
				}

			}

			private static void RefreshImportedComponents(UE.GameObject rootObject,
				IReadOnlyList<(UE.Transform parentLink, UE.Transform childRoot, string rootModelName)> pendingIslandSplits)
			{
				foreach (var modelHelper in rootObject.GetComponentsInChildren<Helper.Model>())
				{
					modelHelper.OnImportCompleted();
				}

				foreach (var linkHelper in rootObject.GetComponentsInChildren<Helper.Link>())
				{
					linkHelper.ResolveArticulationBodies();
				}

				if (pendingIslandSplits != null)
				{
					foreach (var (_, childRoot, _) in pendingIslandSplits)
					{
						if (childRoot == null)
						{
							continue;
						}

						foreach (var linkHelper in childRoot.GetComponentsInChildren<Helper.Link>())
						{
							linkHelper.ResolveArticulationBodies();
						}
					}
				}

				var devices = rootObject.GetComponentsInChildren<Device>();
				foreach (var device in devices)
				{
					device.UpdatePose();
				}
			}

			private static void ShareIslandCollisionGroup(UE.Transform parentLink, UE.Transform childRoot)
			{
				if (!Lge.PhysicsBackend.PhysX5.PhysX5Native.IsAvailable)
				{
					return;
				}
				var island = childRoot.GetComponent<UE.ArticulationBody>();
				var parent = parentLink.GetComponent<UE.ArticulationBody>();
				var parentHelper = parentLink.GetComponent<Helper.Link>();
				if (island == null || parent == null || !island.enabled || !parent.enabled || parentHelper?.RootModel == null)
				{
					return;
				}
				// Same rule as IgnoreSelfCollision: a pair is ignored when either of its links does not self-collide.
				var islandLinks = childRoot.GetComponentsInChildren<Helper.Link>();
				var bodyLinks = parentHelper.RootModel.GetComponentsInChildren<Helper.Link>();
				if (!islandLinks.All(l => !l.isSelfCollide) && !bodyLinks.All(l => !l.isSelfCollide))
				{
					UE.Debug.LogWarning($"[SpecifyPose] '{childRoot.name}': island and model both have self-colliding links; " +
						"PhysX 5 cannot ignore only some of their pairs, so they keep colliding");
					return;
				}
				var result = Lge.PhysicsBackend.PhysX5.PhysX5Native.ShareCollisionGroup(island, parent);
				if (result != Lge.PhysicsBackend.PhysX5.PhysX5Native.Result.Ok)
				{
					UE.Debug.LogWarning($"[SpecifyPose] '{childRoot.name}': sharing the collision group of '{parentLink.name}' failed ({result}); " +
						"the island collides with its model");
				}
			}
		}
	}
}
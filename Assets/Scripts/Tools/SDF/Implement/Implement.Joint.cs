/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using UE = UnityEngine;
using System.Linq;

namespace SDFormat
{
	namespace Implement
	{
		public static class Joint
		{
			// Reparents linkChild (or its whole model root, for cross-model includes)
			// under linkParent, matching the SDF joint's parent/child link
			// relationship. Shared by SetArticulationBodyRelationship (for the
			// normal ArticulationBody chaining path) and by fixed-joint leaves that
			// have their ArticulationBody dropped and skip that path entirely -
			// both still need this transform reparenting to happen.
			public static void ReparentUnderJointParent(UE.Transform linkParent, UE.Transform linkChild)
			{
				var modelTransformParent = linkParent.parent;
				var modelTransformChild = linkChild.parent;

				var linkHelperParent = linkParent.GetComponent<Helper.Link>();
				var linkHelperChild = linkChild.GetComponent<Helper.Link>();

				if (linkHelperChild.Model.Equals(linkHelperParent.Model) ||
					modelTransformChild.Equals(modelTransformParent))
				{
					linkChild.SetParent(linkParent, false);
				}
				else
				{
					// Keep cross-model includes attached through their model root so the
					// authored include pose is still applied to the mounted subtree.
					modelTransformChild.SetParent(linkParent, false);
				}
			}

			public static UE.Pose SetArticulationBodyRelationship(in SDFormat.Joint joint, UE.Transform linkParent, UE.Transform linkChild)
			{
				if (linkParent.GetComponent<UE.ArticulationBody>() == null)
				{
					UE.Debug.LogWarningFormat("LinkParent({0}) has no ArticulationBody -> create empty one", linkParent.name);
					Import.Loader.CreateArticulationBody(linkParent);
				}

				var anchorPose = new UE.Pose
				{
					position = UE.Vector3.zero,
					rotation = UE.Quaternion.identity
				};

				ReparentUnderJointParent(linkParent, linkChild);

				var (jointPos, jointRot) = joint.RawPose.ToUnity();
				anchorPose.position += jointPos;
				anchorPose.rotation *= jointRot;

				return anchorPose;
			}

			public static void SetAnchor(this UE.ArticulationBody body, in UE.Pose parentAnchor)
			{
				body.anchorPosition = parentAnchor.position;
				body.anchorRotation = parentAnchor.rotation;
			}

			// Rotate the anchor so the joint's dominant-axis basis (X->right, Y->up,
			// Z->forward) aligns with the articulated value axis. The X-dominant tie-break
			// (>=) must match the drive/lock branch selection used by the callers.
			// Shared by the revolute / revolute2 / prismatic joint builders.
			private static void ApplyDominantAxisAnchorRotation(this UE.ArticulationBody body, in UE.Vector3 jointAxis)
			{
				var absX = UE.Mathf.Abs(jointAxis.x);
				var absY = UE.Mathf.Abs(jointAxis.y);
				var absZ = UE.Mathf.Abs(jointAxis.z);

				if (absX >= absY && absX >= absZ)
				{
					body.anchorRotation *= UE.Quaternion.FromToRotation(UE.Vector3.right, jointAxis);
				}
				else if (absY >= absX && absY >= absZ)
				{
					body.anchorRotation *= UE.Quaternion.FromToRotation(UE.Vector3.up, jointAxis);
				}
				else
				{
					body.anchorRotation *= UE.Quaternion.FromToRotation(UE.Vector3.forward, jointAxis);
				}
			}

			// SDF: a negative velocity means no limit. URDF exporters write velocity="0" for joints without one, so a
			// limit of 0 is taken as none as well (PhysX 5 enforces it in every solver iteration and the joint drive
			// then cannot hold its target).
			public static bool HasVelocityLimit(in double maxVelocity) => !double.IsInfinity(maxVelocity) && maxVelocity > 0;

			public static void MakeRevoluteJoint(this UE.ArticulationBody body, in JointAxis axis)
			{
				body.jointType = UE.ArticulationJointType.SphericalJoint;
				body.linearDamping = 1.5f;
				body.angularDamping = 2;

				var drive = new UE.ArticulationDrive();

				if (axis.HasJointLimits())
				{
					drive.SetRevoluteDriveLimit(axis);
				}

				drive.forceLimit = double.IsInfinity(axis.Effort) ? float.MaxValue : (float)axis.Effort;

				drive.stiffness = (float)axis.SpringStiffness;
				drive.target = SDF2Unity.CurveOrientation((float)axis.SpringReference);
				drive.damping = (float)axis.Damping;

				body.jointFriction = (float)axis.Friction;
				if (HasVelocityLimit(axis.MaxVelocity))
				{
					body.maxJointVelocity = (float)axis.MaxVelocity;
				}

				var jointAxis = axis.Xyz.ToUnity().normalized;

				body.ApplyDominantAxisAnchorRotation(jointAxis);

				var absX = UE.Mathf.Abs(jointAxis.x);
				var absY = UE.Mathf.Abs(jointAxis.y);
				var absZ = UE.Mathf.Abs(jointAxis.z);

				if (absX >= absY && absX >= absZ)
				{
					body.xDrive = drive;
					body.twistLock = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
					body.swingYLock = UE.ArticulationDofLock.LockedMotion;
					body.swingZLock = UE.ArticulationDofLock.LockedMotion;
				}
				else if (absY >= absX && absY >= absZ)
				{
					body.yDrive = drive;
					body.twistLock = UE.ArticulationDofLock.LockedMotion;
					body.swingYLock = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
					body.swingZLock = UE.ArticulationDofLock.LockedMotion;
				}
				else
				{
					body.zDrive = drive;
					body.twistLock = UE.ArticulationDofLock.LockedMotion;
					body.swingYLock = UE.ArticulationDofLock.LockedMotion;
					body.swingZLock = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
				}
			}

			private static void MakeRevoluteJoint2(this UE.ArticulationBody body, in JointAxis axis1, in JointAxis axis2)
			{
				MakeRevoluteJoint(body, axis1);

				var drive = new UE.ArticulationDrive();

				if (axis2.HasJointLimits())
				{
					drive.SetRevoluteDriveLimit(axis2);
				}

				drive.forceLimit = double.IsInfinity(axis2.Effort) ? float.MaxValue : (float)axis2.Effort;

				var axis2JointFriction = (float)axis2.Friction;

				body.jointFriction = UE.Mathf.Min(body.jointFriction, axis2JointFriction);

				var hasLimit1 = HasVelocityLimit(axis1.MaxVelocity);
				var hasLimit2 = HasVelocityLimit(axis2.MaxVelocity);
				if (hasLimit1 && hasLimit2)
				{
					body.maxJointVelocity = UE.Mathf.Min((float)axis1.MaxVelocity, (float)axis2.MaxVelocity);
				}
				else if (hasLimit2)
				{
					body.maxJointVelocity = (float)axis2.MaxVelocity;
				}

				var joint2Axis = axis2.Xyz.ToUnity().normalized;

				var abs2X = UE.Mathf.Abs(joint2Axis.x);
				var abs2Y = UE.Mathf.Abs(joint2Axis.y);
				var abs2Z = UE.Mathf.Abs(joint2Axis.z);

				body.ApplyDominantAxisAnchorRotation(joint2Axis);

				if (abs2X >= abs2Y && abs2X >= abs2Z)
				{
					body.xDrive = drive;
					body.twistLock = axis2.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
				}
				else if (abs2Y >= abs2X && abs2Y >= abs2Z)
				{
					body.yDrive = drive;
					body.swingYLock = axis2.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
				}
				else
				{
					body.zDrive = drive;
					body.swingZLock = axis2.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
				}
			}

			private static void MakeFixedJoint(this UE.ArticulationBody body)
			{
				body.jointType = UE.ArticulationJointType.FixedJoint;
				body.linearDamping = 2;
				body.angularDamping = 2;
				body.jointFriction = 0;
				body.ApplySolverIterations();
			}

			private static void MakeBallJoint(this UE.ArticulationBody body, in SDFormat.Joint joint)
			{
				body.jointType = UE.ArticulationJointType.SphericalJoint;
				body.linearDamping = 3;
				body.angularDamping = 1;

				body.swingYLock = UE.ArticulationDofLock.FreeMotion;
				body.swingZLock = UE.ArticulationDofLock.FreeMotion;
				body.twistLock = UE.ArticulationDofLock.FreeMotion;

				if (joint.Axis != null)
				{
					body.jointFriction = (float)joint.Axis.Friction;
					body.angularDamping = (float)joint.Axis.Damping;
				}
				else if (joint.Element != null && joint.Element.HasElement("dynamics"))
				{
					var dynamics = joint.Element.FindElement("dynamics");
					var friction = dynamics?.FindElement("friction");
					if (friction?.Value != null)
					{
						body.jointFriction = (float)friction.Value.DoubleValue;
					}

					var damping = dynamics?.FindElement("damping");
					if (damping?.Value != null)
					{
						body.angularDamping = (float)damping.Value.DoubleValue;
					}
				}
			}

			private static void MakePrismaticJoint(this UE.ArticulationBody body, in JointAxis axis)
			{
				body.jointType = UE.ArticulationJointType.PrismaticJoint;
				body.linearDamping = 1.5f;
				body.angularDamping = 1;

				var drive = new UE.ArticulationDrive();

				if (axis.HasJointLimits())
				{
					drive.lowerLimit = (float)axis.Lower;
					drive.upperLimit = (float)axis.Upper;
				}

				if (HasVelocityLimit(axis.MaxVelocity))
				{
					body.maxJointVelocity = (float)axis.MaxVelocity;
				}

				drive.forceLimit = double.IsInfinity(axis.Effort) ? float.MaxValue : (float)axis.Effort;

				drive.stiffness = (float)axis.SpringStiffness;
				drive.target = (float)axis.SpringReference;
				drive.damping = (float)axis.Damping;
				body.jointFriction = (float)axis.Friction;

				var jointAxis = axis.Xyz.ToUnity().normalized;

				var absX = UE.Mathf.Abs(jointAxis.x);
				var absY = UE.Mathf.Abs(jointAxis.y);
				var absZ = UE.Mathf.Abs(jointAxis.z);

				body.ApplyDominantAxisAnchorRotation(jointAxis);

				if (absX >= absY && absX >= absZ)
				{
					body.xDrive = drive;
					body.linearLockX = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
					body.linearLockY = UE.ArticulationDofLock.LockedMotion;
					body.linearLockZ = UE.ArticulationDofLock.LockedMotion;
				}
				else if (absY >= absX && absY >= absZ)
				{
					body.yDrive = drive;
					body.linearLockX = UE.ArticulationDofLock.LockedMotion;
					body.linearLockY = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
					body.linearLockZ = UE.ArticulationDofLock.LockedMotion;
				}
				else
				{
					body.zDrive = drive;
					body.linearLockX = UE.ArticulationDofLock.LockedMotion;
					body.linearLockY = UE.ArticulationDofLock.LockedMotion;
					body.linearLockZ = axis.HasJointLimits() ? UE.ArticulationDofLock.LimitedMotion : UE.ArticulationDofLock.FreeMotion;
				}
			}

			public static void MakeJoint(this UE.ArticulationBody body, in SDFormat.Joint joint)
			{
				switch (joint.Type)
				{
					case JointType.Ball:
						body.MakeBallJoint(joint);
						break;

					case JointType.Prismatic:
						body.MakePrismaticJoint(joint.Axis);
						break;

					case JointType.Revolute:
					case JointType.Continuous:
						body.MakeRevoluteJoint(joint.Axis);
						break;
					case JointType.Universal:
					case JointType.Revolute2:
						body.MakeRevoluteJoint2(joint.Axis, joint.Axis2);
						break;

					case JointType.Fixed:
						body.MakeFixedJoint();
						break;

					case JointType.Gearbox:
						UE.Debug.LogWarning("This type[gearbox] is not supported now.");
						break;

					case JointType.Screw:
						UE.Debug.LogWarning("This type[screw] is not supported now.");
						break;

					default:
						UE.Debug.LogWarningFormat("Check Joint type[{0}]", joint.Type);
						break;
				}
			}

			// The project default (10/5) does not converge the drives of legged models whose light
			// intermediate links carry the whole body (e.g. a 0.03 kg ankle pitch link under 40-70 kg):
			// the drives then act far softer than their stiffness and a standing robot falls over.
			public const int SolverIterations = 30;
			public const int SolverVelocityIterations = 15;

			public static void ApplySolverIterations(this UE.ArticulationBody body)
			{
				body.solverIterations = SolverIterations;
				body.solverVelocityIterations = SolverVelocityIterations;
			}

			// maxJointVelocity written by MakeJoint() while the body is still disabled (SDF
			// import order) is reset to the default (100) when the body is enabled. Call this
			// after enabling to re-apply the SDF <velocity> limit kept on Helper.Link.
			public static void ApplyJointVelocityLimit(this UE.ArticulationBody body)
			{
				var linkHelper = body.GetComponent<Helper.Link>();
				if (linkHelper == null)
				{
					return;
				}

				var limit = linkHelper.JointAxisLimitVelocity;
				var limit2 = linkHelper.JointAxis2LimitVelocity;
				if (!float.IsNaN(limit2))
				{
					limit = float.IsNaN(limit) ? limit2 : UE.Mathf.Min(limit, limit2);
				}

				if (!float.IsNaN(limit))
				{
					body.maxJointVelocity = limit;
				}
			}

			private static void SetRevoluteDriveLimit(this ref UE.ArticulationDrive drive, in JointAxis axis)
			{
				drive.lowerLimit = SDF2Unity.CurveOrientation((float)axis.Upper);
				drive.upperLimit = SDF2Unity.CurveOrientation((float)axis.Lower);
			}

			public static UE.Transform FindTransformByName(this UE.GameObject targetObject, string name)
			{
				return targetObject?.transform.FindTransformByName(name);
			}

			public static UE.Transform FindTransformByName(this UE.Transform targetTransform, string name)
			{
				UE.Transform foundLinkObject = null;

				(var modelName, var linkName) = SDF2Unity.GetModelLinkName(name, targetTransform.name);

				if (string.IsNullOrEmpty(modelName))
				{
					foundLinkObject = targetTransform.GetComponentsInChildren<UE.Transform>().FirstOrDefault(x => x.name.Equals(name));
				}
				else
				{
					// Search within the current model scope first to avoid name collisions
					// between sibling models (e.g., left_hand/finger_1 vs right_hand/finger_1)
					var modelHelper = targetTransform.GetComponentsInChildren<Helper.Model>().FirstOrDefault(x => x.name.Equals(modelName));

					// Fallback to root model scope for cross-model references
					if (modelHelper == null)
					{
						var rootTransform = targetTransform;
						while (!rootTransform.IsRootModel())
						{
							rootTransform = rootTransform.parent;
						}
						modelHelper = rootTransform.GetComponentsInChildren<Helper.Model>().FirstOrDefault(x => x.name.Equals(modelName));
#if UNITY_EDITOR
						UE.Debug.LogWarning($"[FindTransformByName] Fallback to root for '{name}': target='{targetTransform.name}', modelName='{modelName}', found='{modelHelper?.name}'");
#endif
					}

					var modelTransform = modelHelper?.transform;
					if (modelTransform != null)
					{
						var foundLinkHelper = modelTransform.GetComponentsInChildren<Helper.Link>().FirstOrDefault(x => x.transform.name.Equals(linkName));
						foundLinkObject = foundLinkHelper?.transform;
					}
				}

#if UNITY_EDITOR
				LoadLog.Add("FindTransformByName", $"{name} (target={targetTransform.name}) -> {foundLinkObject?.name ?? "NULL"} (parent={foundLinkObject?.parent?.name ?? "NULL"})");
#endif
				return foundLinkObject;
			}
		}
	}
}
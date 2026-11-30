/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using PhysX5Info = Lge.PhysicsBackend.PhysX5.PhysicsBackendInfo;

namespace CLOiSim.Tests.EditMode
{
	// Guards the committed physics configuration. Unity upgrades and Project Settings edits
	// can silently reset these values; the backend selection also catches a fresh clone whose
	// PhysX 5 library has not been loaded yet (the editor needs one restart after the install).
	public class PhysicsProjectSettingsTests
	{
		private const string DynamicsManagerPath = "ProjectSettings/DynamicsManager.asset";

		private static string ReadSetting(in string assetPath, in string key)
		{
			var text = File.ReadAllText(assetPath);
			var match = Regex.Match(text, @"^\s*" + Regex.Escape(key) + @":\s*(\S+)\s*$", RegexOptions.Multiline);
			Assert.That(match.Success, Is.True, $"'{key}' not found in {assetPath}");
			return match.Groups[1].Value;
		}

		[Test]
		public void SelectedBackend_IsPhysX5()
		{
			var id = uint.Parse(ReadSetting(DynamicsManagerPath, "m_CurrentBackendId"));
			Assert.That(id, Is.EqualTo(PhysX5Info.IntegrationId),
				"m_CurrentBackendId must select the PhysX 5 backend (Tools/Physics Backend/PhysX 5).");
		}

		[Test]
		public void ActiveBackend_IsPhysX5AndNotFallback()
		{
			var current = Physics.GetCurrentIntegrationInfo();
			Assert.That(current.isFallback, Is.False,
				"The fallback (null) backend is active: restart the editor once after the PhysX 5 library was installed.");
			Assert.That(current.id, Is.EqualTo(PhysX5Info.IntegrationId), $"Active backend is '{current.name}'.");
		}

		[TestCase("m_SolverType", "1")] // TGS
		[TestCase("m_DefaultSolverIterations", "10")]
		[TestCase("m_DefaultSolverVelocityIterations", "5")]
		[TestCase("m_DefaultContactOffset", "0.001")]
		[TestCase("m_AutoSyncTransforms", "0")]
		[TestCase("m_EnableEnhancedDeterminism", "1")]
		[TestCase("m_ImprovedPatchFriction", "1")]
		[TestCase("m_BroadphaseType", "0")] // sweep and prune
		public void DynamicsManager_KeepsCommittedValue(string key, string expected)
		{
			Assert.That(ReadSetting(DynamicsManagerPath, key), Is.EqualTo(expected));
		}

		[Test]
		public void DynamicsManager_GravityIsEarthStandard()
		{
			Assert.That(File.ReadAllText(DynamicsManagerPath), Does.Contain("m_Gravity: {x: 0, y: -9.807, z: 0}"));
		}

		[Test]
		public void FixedTimestep_Is100Hz()
		{
			Assert.That(Time.fixedDeltaTime, Is.EqualTo(0.01f).Within(1e-6f));
		}
	}

	// Implement.Joint maps an SDF joint onto ArticulationBody joint type, DOF locks, drives and
	// anchor rotation. These pin the current mapping, including the SDF -> Unity axis conversion
	// (Unity = (-SDF.y, SDF.z, SDF.x)) and the sign flip of revolute limits.
	public class JointImplementTests
	{
		private GameObject _root;
		private ArticulationBody _body;

		[SetUp]
		public void SetUp()
		{
			_root = new GameObject("joint-test-root");
			var rootBody = _root.AddComponent<ArticulationBody>();
			rootBody.enabled = false;

			var child = new GameObject("joint-test-child");
			child.transform.SetParent(_root.transform, false);
			// Same state as during SDF import: link bodies stay disabled until SpecifyPose(),
			// and Import.Link.CreateArticulationBody() starts the anchor at identity (a new
			// ArticulationBody's default anchorRotation is not identity).
			_body = child.AddComponent<ArticulationBody>();
			_body.enabled = false;
			_body.matchAnchors = true;
			_body.anchorPosition = Vector3.zero;
			_body.anchorRotation = Quaternion.identity;
		}

		[TearDown]
		public void TearDown()
		{
			Object.DestroyImmediate(_root);
		}

		private static SDFormat.Joint MakeSdfJoint(SDFormat.JointType type, SDFormat.JointAxis axis = null, SDFormat.JointAxis axis2 = null)
		{
			return new SDFormat.Joint { Name = "test_joint", Type = type, Axis = axis, Axis2 = axis2 };
		}

		private static SDFormat.JointAxis Axis(double x, double y, double z)
		{
			return new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(x, y, z) };
		}

		private static void AssertRotatesRightTo(in Quaternion rotation, in Vector3 expected)
		{
			var mapped = rotation * Vector3.right;
			Assert.That(Vector3.Distance(mapped, expected), Is.LessThan(1e-4f), $"anchorRotation maps right to {mapped}");
		}

		[Test]
		public void Revolute_AboutSdfZ_UsesUnityYDriveWithFreeSwingY()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute, Axis(0, 0, 1)));

			Assert.That(_body.jointType, Is.EqualTo(ArticulationJointType.SphericalJoint));
			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(Quaternion.Angle(_body.anchorRotation, Quaternion.identity), Is.LessThan(1e-3f));
		}

		[Test]
		public void Revolute_AboutSdfY_UsesTwistWithAnchorFlippedToUnityMinusX()
		{
			// SDF +y (left) is Unity -x.
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute, Axis(0, 1, 0)));

			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			AssertRotatesRightTo(_body.anchorRotation, Vector3.left);
		}

		[Test]
		public void Revolute_WithLimits_IsLimitedAndFlipsLimitsIntoDegrees()
		{
			var axis = Axis(1, 0, 0); // SDF +x (forward) is Unity +z -> swing Z
			axis.Lower = -1.0;
			axis.Upper = 2.0;

			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute, axis));

			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.LimitedMotion));
			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			// Right-handed SDF angles become left-handed Unity angles: [lower, upper] -> [-upper, -lower].
			Assert.That(_body.zDrive.lowerLimit, Is.EqualTo(-2.0f * Mathf.Rad2Deg).Within(1e-3f));
			Assert.That(_body.zDrive.upperLimit, Is.EqualTo(1.0f * Mathf.Rad2Deg).Within(1e-3f));
		}

		[Test]
		public void Revolute_MapsDynamicsOntoDrive()
		{
			var axis = Axis(0, 0, 1);
			axis.Damping = 0.7;
			axis.Friction = 0.2;
			axis.SpringStiffness = 3.0;
			axis.SpringReference = 0.5;
			axis.Effort = 12.0;
			axis.MaxVelocity = 4.0;

			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute, axis));

			var drive = _body.yDrive;
			Assert.That(drive.damping, Is.EqualTo(0.7f).Within(1e-6f));
			Assert.That(drive.stiffness, Is.EqualTo(3.0f).Within(1e-6f));
			Assert.That(drive.target, Is.EqualTo(-0.5f * Mathf.Rad2Deg).Within(1e-3f));
			Assert.That(drive.forceLimit, Is.EqualTo(12.0f).Within(1e-6f));
			Assert.That(_body.jointFriction, Is.EqualTo(0.2f).Within(1e-6f));
			// maxJointVelocity is covered by PhysicsSimulationSmokeTests: a disabled body read it back as 0.
		}

		[Test]
		public void Revolute_InfiniteEffort_UsesMaxForceLimit()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute, Axis(0, 0, 1)));

			Assert.That(_body.yDrive.forceLimit, Is.EqualTo(float.MaxValue));
		}

		[Test]
		public void Continuous_IsUnlimitedRevolute()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Continuous, Axis(0, 1, 0)));

			Assert.That(_body.jointType, Is.EqualTo(ArticulationJointType.SphericalJoint));
			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
		}

		[Test]
		public void Revolute2_FreesBothAxes()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Revolute2, Axis(0, 0, 1), Axis(0, 1, 0)));

			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.FreeMotion)); // SDF z
			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.FreeMotion)); // SDF y
			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.LockedMotion));
		}

		[Test]
		public void Prismatic_AlongSdfX_UsesLinearZWithUnflippedLimits()
		{
			// The NR bumper: prismatic along SDF x with limits [-0.008, 0].
			var axis = Axis(1, 0, 0);
			axis.Lower = -0.008;
			axis.Upper = 0.0;

			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Prismatic, axis));

			Assert.That(_body.jointType, Is.EqualTo(ArticulationJointType.PrismaticJoint));
			Assert.That(_body.linearLockZ, Is.EqualTo(ArticulationDofLock.LimitedMotion));
			Assert.That(_body.linearLockX, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.linearLockY, Is.EqualTo(ArticulationDofLock.LockedMotion));
			Assert.That(_body.zDrive.lowerLimit, Is.EqualTo(-0.008f).Within(1e-6f));
			Assert.That(_body.zDrive.upperLimit, Is.EqualTo(0.0f).Within(1e-6f));
		}

		[Test]
		public void Fixed_IsFixedJoint()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Fixed));

			Assert.That(_body.jointType, Is.EqualTo(ArticulationJointType.FixedJoint));
		}

		[Test]
		public void Ball_WithoutAxis_FreesAllSwingAndTwist()
		{
			SDFormat.Implement.Joint.MakeJoint(_body, MakeSdfJoint(SDFormat.JointType.Ball));

			Assert.That(_body.jointType, Is.EqualTo(ArticulationJointType.SphericalJoint));
			Assert.That(_body.twistLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
			Assert.That(_body.swingYLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
			Assert.That(_body.swingZLock, Is.EqualTo(ArticulationDofLock.FreeMotion));
		}
	}

	// Motor.CheckDriveType switches an undamped Force drive to Velocity, otherwise the wheel
	// gets no torque. It once compared against float.Epsilon, which fails for 0 when denormals
	// are flushed to zero (FTZ/DAZ).
	public class MotorDriveTypeTests
	{
		private GameObject _wheel;
		private ArticulationBody _body;

		[SetUp]
		public void SetUp()
		{
			_wheel = new GameObject("motor-test-wheel");
			_body = _wheel.AddComponent<ArticulationBody>();
			_body.enabled = false;
		}

		[TearDown]
		public void TearDown()
		{
			Object.DestroyImmediate(_wheel);
		}

		private void SetDamping(float damping)
		{
			var drive = _body.xDrive;
			drive.damping = damping;
			_body.xDrive = drive;
			drive = _body.yDrive;
			drive.damping = damping;
			_body.yDrive = drive;
			drive = _body.zDrive;
			drive.damping = damping;
			_body.zDrive = drive;
		}

		[Test]
		public void ZeroDamping_SwitchesToVelocityDrive()
		{
			SetDamping(0f);
			LogAssert.Expect(LogType.Warning, new Regex("Force DriveType requires valid damping"));

			var motor = new Motor(_wheel);

			Assert.That(motor.DriveType, Is.EqualTo(ArticulationDriveType.Velocity));
			Assert.That(_body.xDrive.driveType, Is.EqualTo(ArticulationDriveType.Velocity));
		}

		[Test]
		public void PositiveDamping_KeepsForceDrive()
		{
			SetDamping(0.5f);

			var motor = new Motor(_wheel);

			Assert.That(motor.DriveType, Is.EqualTo(ArticulationDriveType.Force));
			Assert.That(_body.xDrive.driveType, Is.EqualTo(ArticulationDriveType.Force));
		}
	}

	// Steps the active physics backend in an isolated preview scene. Each test builds its bodies
	// in its own scene and closes the whole scene afterwards: destroying a live ArticulationBody
	// hierarchy object by object crashed built-in PhysX 4 on a later teardown, while tearing a
	// scene down at once is the path CLOiSim itself relies on.
	[Category("PhysicsSimulation")]
	public class PhysicsSimulationSmokeTests
	{
		private const float Step = 0.01f;

		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
			Assert.That(_physics.IsValid(), Is.True, "Preview scene has no physics scene.");
		}

		[TearDown]
		public void TearDown()
		{
			EditorSceneManager.ClosePreviewScene(_scene);
		}

		private GameObject Spawn(in string name, in Vector3 position)
		{
			var go = new GameObject(name);
			SceneManager.MoveGameObjectToScene(go, _scene);
			go.transform.position = position;
			return go;
		}

		private void Simulate(int steps)
		{
			for (var i = 0; i < steps; i++)
			{
				_physics.Simulate(Step);
			}
		}

		[Test]
		public void FreeFall_FollowsGravity()
		{
			var box = Spawn("falling-box", new Vector3(0, 10, 0));
			box.AddComponent<BoxCollider>();
			var body = box.AddComponent<Rigidbody>();
			body.linearDamping = 0f;

			const int steps = 50;
			Simulate(steps);

			// Semi-implicit Euler: drop = g * dt^2 * n(n+1)/2 (1.25 m for 0.5 s); the analytic ½gt² is 1.226 m.
			var g = Mathf.Abs(Physics.gravity.y);
			var expectedDrop = g * Step * Step * steps * (steps + 1) / 2f;
			Assert.That(10f - box.transform.position.y, Is.EqualTo(expectedDrop).Within(0.05f));
			Assert.That(body.linearVelocity.y, Is.EqualTo(-g * steps * Step).Within(0.05f));
		}

		[Test]
		public void Box_ComesToRestOnStaticFloor()
		{
			var floor = Spawn("floor", new Vector3(0, -0.5f, 0));
			floor.AddComponent<BoxCollider>().size = new Vector3(20, 1, 20);

			var box = Spawn("box", new Vector3(0, 1, 0));
			box.AddComponent<BoxCollider>();
			var body = box.AddComponent<Rigidbody>();

			Simulate(300);

			Assert.That(box.transform.position.y, Is.EqualTo(0.5f).Within(0.02f));
			Assert.That(body.linearVelocity.magnitude, Is.LessThan(0.05f));
		}

		// SDF import calls MakeJoint() on disabled link bodies and enables them later; enabling
		// resets maxJointVelocity to the default (100). Import.Util re-applies the SDF <velocity>
		// limit kept on Helper.Link via ApplyJointVelocityLimit() right after enabling.
		[Test]
		public void MaxJointVelocity_SetOnDisabledBody_IsKeptAfterEnable()
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("link");
			link.transform.SetParent(root.transform, false);
			var body = link.AddComponent<ArticulationBody>();
			body.enabled = false;
			body.anchorRotation = Quaternion.identity;

			var axis = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 0, 1), MaxVelocity = 4.0 };
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint { Type = SDFormat.JointType.Revolute, Axis = axis });
			// Import.Joint keeps the SDF limit on the link helper.
			link.AddComponent<SDFormat.Helper.Link>().JointAxisLimitVelocity = 4f;

			// Same as Import.Util.SpecifyPose: enable, then re-apply the limit.
			body.enabled = true;
			SDFormat.Implement.Joint.ApplyJointVelocityLimit(body);
			Simulate(1);

			Assert.That(body.maxJointVelocity, Is.EqualTo(4.0f).Within(1e-4f),
				"SDF <velocity> limit was lost: maxJointVelocity set on a disabled body did not survive enabling it.");
		}

		[Test]
		public void MaxJointVelocity_SetOnEnabledBody_IsKept()
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("link");
			link.transform.SetParent(root.transform, false);
			var body = link.AddComponent<ArticulationBody>();
			body.anchorRotation = Quaternion.identity;
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint
			{
				Type = SDFormat.JointType.Revolute,
				Axis = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 0, 1) }
			});
			Simulate(1);

			body.maxJointVelocity = 4f;
			Simulate(1);

			Assert.That(body.maxJointVelocity, Is.EqualTo(4.0f).Within(1e-4f));
		}

		// Every joint property MakeJoint() writes while the body is disabled (the SDF import
		// order) should still be there after the body is enabled and simulated.
		[Test]
		public void JointProperties_SetOnDisabledBody_SurviveEnable()
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("link");
			link.transform.SetParent(root.transform, false);
			var body = link.AddComponent<ArticulationBody>();
			body.enabled = false;
			body.matchAnchors = true;
			body.anchorPosition = new Vector3(0.1f, 0.2f, 0.3f);
			body.anchorRotation = Quaternion.identity;

			var axis = new SDFormat.JointAxis
			{
				Xyz = new SDFormat.Math.Vector3d(0, 1, 0),
				Lower = -1.0,
				Upper = 2.0,
				Damping = 0.7,
				Friction = 0.2,
				SpringStiffness = 3.0,
				SpringReference = 0.5,
				Effort = 12.0,
			};
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint { Type = SDFormat.JointType.Revolute, Axis = axis });

			var expectedDrive = body.xDrive;
			var expected = (body.jointType, body.twistLock, body.swingYLock, body.swingZLock,
				body.jointFriction, body.linearDamping, body.angularDamping, body.anchorPosition, body.anchorRotation);

			body.enabled = true;
			Simulate(1);

			var actualDrive = body.xDrive;
			var actual = (body.jointType, body.twistLock, body.swingYLock, body.swingZLock,
				body.jointFriction, body.linearDamping, body.angularDamping, body.anchorPosition, body.anchorRotation);

			var lost = new System.Collections.Generic.List<string>();
			void Check(string name, float before, float after)
			{
				if (Mathf.Abs(before - after) > 1e-3f * Mathf.Max(1f, Mathf.Abs(before)))
					lost.Add($"{name}: {before} -> {after}");
			}
			if (expected.jointType != actual.jointType) lost.Add($"jointType: {expected.jointType} -> {actual.jointType}");
			if (expected.twistLock != actual.twistLock) lost.Add($"twistLock: {expected.twistLock} -> {actual.twistLock}");
			if (expected.swingYLock != actual.swingYLock) lost.Add($"swingYLock: {expected.swingYLock} -> {actual.swingYLock}");
			if (expected.swingZLock != actual.swingZLock) lost.Add($"swingZLock: {expected.swingZLock} -> {actual.swingZLock}");
			Check("jointFriction", expected.jointFriction, actual.jointFriction);
			Check("linearDamping", expected.linearDamping, actual.linearDamping);
			Check("angularDamping", expected.angularDamping, actual.angularDamping);
			Check("anchorPosition.x", expected.anchorPosition.x, actual.anchorPosition.x);
			Check("anchorPosition.y", expected.anchorPosition.y, actual.anchorPosition.y);
			Check("anchorPosition.z", expected.anchorPosition.z, actual.anchorPosition.z);
			Check("anchorRotation angle", 0f, Quaternion.Angle(expected.anchorRotation, actual.anchorRotation));
			Check("xDrive.lowerLimit", expectedDrive.lowerLimit, actualDrive.lowerLimit);
			Check("xDrive.upperLimit", expectedDrive.upperLimit, actualDrive.upperLimit);
			Check("xDrive.stiffness", expectedDrive.stiffness, actualDrive.stiffness);
			Check("xDrive.damping", expectedDrive.damping, actualDrive.damping);
			Check("xDrive.forceLimit", expectedDrive.forceLimit, actualDrive.forceLimit);
			Check("xDrive.target", expectedDrive.target, actualDrive.target);

			Assert.That(lost, Is.Empty, "Lost after enabling: " + string.Join(", ", lost));
		}

		[Test]
		public void VelocityDrivenWheel_TurnsAndReportsBackendSpecificJointRange()
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;
			rootBody.useGravity = false;

			var wheel = new GameObject("wheel");
			wheel.transform.SetParent(root.transform, false);
			var wheelBody = wheel.AddComponent<ArticulationBody>();
			wheelBody.useGravity = false;
			wheelBody.mass = 1f;
			// Same joint setup as an SDF continuous wheel about SDF y.
			SDFormat.Implement.Joint.MakeJoint(wheelBody, new SDFormat.Joint { Type = SDFormat.JointType.Continuous, Axis = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 1, 0) } });

			var drive = wheelBody.xDrive;
			drive.driveType = ArticulationDriveType.Velocity;
			drive.damping = 100f;
			drive.forceLimit = float.MaxValue;
			drive.targetVelocity = 360f; // deg/s
			wheelBody.xDrive = drive;

			Simulate(200); // 2 s -> about 4π rad

			Assert.That(wheelBody.dofCount, Is.EqualTo(1));
			var position = wheelBody.jointPosition[0];
			Assert.That(Mathf.Abs(wheelBody.jointVelocity[0]), Is.EqualTo(2f * Mathf.PI).Within(0.5f), "wheel speed (rad/s)");

			var backend = Physics.GetCurrentIntegrationInfo();
			if (backend.id == PhysX5Info.IntegrationId)
			{
				// PhysX 5 reports continuous positions for 1-DOF spherical joints.
				Assert.That(Mathf.Abs(position), Is.GreaterThan(3f * Mathf.PI), "joint position should accumulate past ±π");
			}
			else
			{
				// Built-in PhysX 4 wraps the position.
				Assert.That(Mathf.Abs(position), Is.LessThanOrEqualTo(Mathf.PI + 1e-3f));
			}
		}
	}
}

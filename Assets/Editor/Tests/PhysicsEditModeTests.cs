/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using PhysX5Info = Lge.PhysicsBackend.PhysX5.PhysicsBackendInfo;
using PhysX5Native = Lge.PhysicsBackend.PhysX5.PhysX5Native;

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

		[TestCase(0.0, false)]
		[TestCase(-1.0, false)]
		[TestCase(double.PositiveInfinity, false)]
		[TestCase(double.NegativeInfinity, false)]
		[TestCase(double.NaN, false)]
		[TestCase(3.5, true)]
		public void HasVelocityLimit_AcceptsOnlyPositiveFiniteValues(double maxVelocity, bool expected)
		{
			Assert.That(SDFormat.Implement.Joint.HasVelocityLimit(maxVelocity), Is.EqualTo(expected));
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

		private sealed class WheelTestDrive : DifferentialDrive
		{
			public WheelTestDrive(Transform root) : base(root) { }

			public void Attach(Location location, Motor motor)
			{
				_motorList[location] = motor;
			}
		}

		[TestCase(MotorControl.Location.FRONT_WHEEL_LEFT)]
		[TestCase(MotorControl.Location.REAR_WHEEL_LEFT)]
		public void DifferentialDrive_BrakesOnCurrentSampleAndRebasesAfterReset(MotorControl.Location location)
		{
			var root = Spawn("robot", Vector3.zero);
			root.AddComponent<ArticulationBody>().immovable = true;
			var wheel = Spawn("wheel", Vector3.right);
			wheel.transform.SetParent(root.transform);
			var body = wheel.AddComponent<ArticulationBody>();
			body.jointType = ArticulationJointType.RevoluteJoint;
			body.twistLock = ArticulationDofLock.FreeMotion;
			body.xDrive = new ArticulationDrive { damping = 1f, forceLimit = 100f };
			Simulate(1);

			var drive = new WheelTestDrive(root.transform);
			var motor = new Motor(wheel);
			motor.SetPID(1, 0, 0, -100, 100, -1000, 1000);
			drive.Attach(location, motor);
			drive.Update(null, Step);
			body.jointPosition = new ArticulationReducedSpace(0.02f);
			drive.Update(null, Step);
			Assert.That(body.xDrive.targetVelocity, Is.LessThan(0f));

			drive.Reset();
			drive.Update(null, Step);
			Assert.That(body.xDrive.targetVelocity, Is.Zero.Within(1e-5f));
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

		[Test]
		public void MakeJoint_RevoluteAndPrismatic_UnlimitedVelocityPreservesDefaultAndPositiveApplies(
			[Values(SDFormat.JointType.Revolute, SDFormat.JointType.Prismatic)] SDFormat.JointType jointType,
			[Values(0.0, -1.0, double.PositiveInfinity, 3.5)] double maxVelocity)
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("link");
			link.transform.SetParent(root.transform, false);
			var body = link.AddComponent<ArticulationBody>();
			body.anchorRotation = Quaternion.identity;
			var defaultVelocity = body.maxJointVelocity;
			Assert.That(defaultVelocity, Is.GreaterThan(0f));

			var axis = new SDFormat.JointAxis
			{
				Xyz = new SDFormat.Math.Vector3d(0, 0, 1),
				MaxVelocity = maxVelocity
			};
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint { Type = jointType, Axis = axis });
			Simulate(1);

			var expected = SDFormat.Implement.Joint.HasVelocityLimit(maxVelocity) ? (float)maxVelocity : defaultVelocity;
			Assert.That(body.maxJointVelocity, Is.EqualTo(expected).Within(1e-4f));
		}

		[TestCase(-1.0, 4.0, 4.0f)]
		[TestCase(4.0, 0.0, 4.0f)]
		[TestCase(6.0, 2.5, 2.5f)]
		[TestCase(0.0, -1.0, float.NaN)]
		public void MakeJoint_Revolute2_CombinesValidVelocityLimitsOnly(double maxVel1, double maxVel2, float expectedOrNaN)
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("link");
			link.transform.SetParent(root.transform, false);
			var body = link.AddComponent<ArticulationBody>();
			body.anchorRotation = Quaternion.identity;
			var defaultVelocity = body.maxJointVelocity;
			Assert.That(defaultVelocity, Is.GreaterThan(0f));

			var axis1 = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 0, 1), MaxVelocity = maxVel1 };
			var axis2 = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 1, 0), MaxVelocity = maxVel2 };
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint
			{
				Type = SDFormat.JointType.Revolute2,
				Axis = axis1,
				Axis2 = axis2
			});
			Simulate(1);

			var expected = float.IsNaN(expectedOrNaN) ? defaultVelocity : expectedOrNaN;
			Assert.That(body.maxJointVelocity, Is.EqualTo(expected).Within(1e-4f));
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

	// The PhysX 5 side channel names backend objects by the Unity EntityId of their component. These check that
	// the id C# reads (EntityId.ToULong(GetEntityId())) is the one the backend reads from the engine object.
	[Category("PhysicsSimulation")]
	public class PhysX5SideChannelTests
	{
		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			if (!PhysX5Info.IsActive)
			{
				Assert.Ignore("PhysX 5 is not the active backend.");
			}
			Assert.That(PhysX5Native.IsAvailable, Is.True,
				"PhysX 5 is active but its library has no side channel: reinstall the native plugin and restart the editor.");
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
		}

		[TearDown]
		public void TearDown()
		{
			if (_scene.IsValid())
			{
				EditorSceneManager.ClosePreviewScene(_scene);
			}
		}

		private GameObject Spawn(in string name, in Vector3 position)
		{
			var go = new GameObject(name);
			SceneManager.MoveGameObjectToScene(go, _scene);
			go.transform.position = position;
			return go;
		}

		[Test]
		public void WorldIncludePlugin_OverridesDetachedHandsDespiteNestedFlag()
		{
			var instance = typeof(Main).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static);
			var previous = instance.GetValue(null);
			var world = Spawn("World", Vector3.zero);
			var main = Spawn("main", Vector3.zero).AddComponent<Main>();
			typeof(Main).GetField("_worldRoot", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(main, world);
			instance.SetValue(null, main);
			try
			{
				var model = Spawn("robot", Vector3.zero);
				model.transform.SetParent(world.transform);
				model.AddComponent<SDFormat.Helper.Model>().isNested = true;
				var root = model.AddComponent<ArticulationBody>();
				var islands = Spawn("robot_DetachedIslands", Vector3.zero);
				islands.transform.SetParent(world.transform);
				var hand = Spawn("hand", Vector3.right);
				hand.transform.SetParent(islands.transform);
				var handRoot = hand.AddComponent<ArticulationBody>();
				ApplyTestSolverPlugin(model);
				foreach (var body in new[] { root, handRoot })
				{
					Assert.That(body.solverIterations, Is.EqualTo(30));
					Assert.That(body.solverVelocityIterations, Is.EqualTo(15));
				}
			}
			finally
			{
				instance.SetValue(null, previous);
			}
		}

		[TestCase(null, "<kp>500</kp><kd>30</kd>", true)]
		[TestCase("1", "<kp>500</kp>", true)]
		[TestCase("0", "<kp>500</kp><kd>30</kd>", false)]
		[TestCase(null, "<min_depth>0.001</min_depth>", false)]
		[TestCase(null, "<kd>30</kd>", false)]
		[TestCase(null, "<kp>500</kp><kd>-1</kd>", false)]
		[TestCase(null, "<kp>0</kp>", false)]
		[TestCase(null, "<kp>-500</kp>", false)]
		[TestCase(null, "<kp>1e40</kp>", false)]
		[TestCase(null, "<kp>500</kp><kd>1e40</kd>", false)]
		[TestCase(null, "<kp>500</kp><kd>0</kd>", true)]
		public void CompliantContact_OnlySoftensExplicitShape(string flag, string xml, bool soft)
		{
			var key = CLOiSimEnv.PhysXCompliantContact;
			var previous = System.Environment.GetEnvironmentVariable(key);
			try
			{
				System.Environment.SetEnvironmentVariable(key, flag);
				var sdf = new SDFormat.Root();
				sdf.LoadSdfString("<sdf version='1.12'><model name='robot'><link name='base'><collision name='wheel'>"
					+ "<geometry><sphere><radius>0.5</radius></sphere></geometry><surface><contact><ode>"
					+ xml + "</ode></contact></surface></collision></link></model></sdf>");
				var ode = sdf.StandaloneModel.Links[0].Collisions[0].SurfaceInfo.ContactInfo.OdeParams;
				var floor = Spawn("floor", Vector3.down * 0.5f).AddComponent<BoxCollider>();
				floor.size = new Vector3(10f, 1f, 10f);
				var wheel = Spawn("wheel", Vector3.up * 0.5f);
				var control = Spawn("rigid", wheel.transform.position + Vector3.right * 2f);
				wheel.AddComponent<SphereCollider>();
				control.AddComponent<SphereCollider>();
				var a = wheel.AddComponent<Rigidbody>();
				var b = control.AddComponent<Rigidbody>();
				Physics.SyncTransforms();
				SDFormat.Implement.Collision.ApplyCompliantContact(wheel, ode);
				for (var i = 0; i < 100; i++)
					_physics.Simulate(0.001f);
				Assert.That(b.position.y, Is.EqualTo(0.5f).Within(0.002f));
				Assert.That(b.position.y - a.position.y, soft ? Is.GreaterThan(0.005f) : Is.LessThan(0.002f));
			}
			finally
			{
				System.Environment.SetEnvironmentVariable(key, previous);
			}
		}

		[TestCase(null, 0.001f, 4, 2)]
		[TestCase("0", 0.001f, 10, 5)]
		[TestCase("1", 0f, 10, 5)]
		[TestCase("1", 0.004f, 6, 3)]
		[TestCase("1", 0.001f, 4, 2)]
		[TestCase("1", 0.00001f, 2, 1)]
		public void AutoIterations_UsesEffectiveFrequencyBeforePartialOverride(
			string enabled, float maxStep, int position, int velocity)
		{
			var variable = CLOiSimEnv.PhysXAutoIterations;
			var previous = System.Environment.GetEnvironmentVariable(variable);
			var instance = typeof(Main).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static);
			var previousMain = instance.GetValue(null);
			var world = Spawn("World", Vector3.zero);
			var main = Spawn("main", Vector3.zero).AddComponent<Main>();
			typeof(Main).GetField("_worldRoot", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(main, world);
			instance.SetValue(null, main);
			try
			{
				System.Environment.SetEnvironmentVariable(variable, enabled);
				var model = Spawn("robot", Vector3.zero);
				model.transform.SetParent(world.transform);
				model.AddComponent<SDFormat.Helper.Model>();
				var body = model.AddComponent<ArticulationBody>();
				SDFormat.Implement.Joint.ApplySolverIterations(body);
				Physx5Plugin.ApplyAutoIterations(model, maxStep);
				Assert.That(body.solverIterations, Is.EqualTo(position));
				Assert.That(body.solverVelocityIterations, Is.EqualTo(velocity));
				ApplyTestSolverPlugin(model, "");
				Assert.That(body.solverIterations, Is.EqualTo(30));
				Assert.That(body.solverVelocityIterations, Is.EqualTo(velocity));
			}
			finally
			{
				instance.SetValue(null, previousMain);
				System.Environment.SetEnvironmentVariable(variable, previous);
			}
		}

		private static void ApplyTestSolverPlugin(GameObject model,
			string velocity = "<velocity_iterations>15</velocity_iterations>")
		{
			var sdf = new SDFormat.Root();
			sdf.LoadSdfString("<sdf version='1.11'><model name='robot'><link name='base'/>"
				+ "<plugin name='physics' filename='Physx5Plugin'><solver><position_iterations>30</position_iterations>"
				+ velocity + "</solver></plugin></model></sdf>");
			var plugin = model.AddComponent<Physx5Plugin>();
			plugin.SetPluginParameters(sdf.StandaloneModel.Plugins[0]);
			var start = typeof(Physx5Plugin).GetMethod("OnStart", BindingFlags.Instance | BindingFlags.NonPublic);
			var routine = (System.Collections.IEnumerator)start.Invoke(plugin, null);
			while (routine.MoveNext()) { }
		}

		[Test]
		public void NestedModelPlugin_OnlyOverridesItsOwnArticulation()
		{
			var model = Spawn("robot", Vector3.zero);
			model.AddComponent<SDFormat.Helper.Model>().isNested = true;
			var robot = model.AddComponent<ArticulationBody>();
			var neighbour = Spawn("other", Vector3.right).AddComponent<ArticulationBody>();
			SDFormat.Implement.Joint.ApplySolverIterations(robot);
			SDFormat.Implement.Joint.ApplySolverIterations(neighbour);
			ApplyTestSolverPlugin(model);
			Assert.That(robot.solverIterations, Is.EqualTo(30));
			Assert.That(robot.solverVelocityIterations, Is.EqualTo(15));
			Assert.That(neighbour.solverIterations, Is.EqualTo(Physics.defaultSolverIterations));
			Assert.That(neighbour.solverVelocityIterations, Is.EqualTo(Physics.defaultSolverVelocityIterations));
		}

		[TestCase("", 1)]
		[TestCase("<max_step_size>0.01</max_step_size>", 1)]
		[TestCase("<max_step_size>0.005</max_step_size>", 2)]
		[TestCase("<max_step_size>0.002</max_step_size>", 5)]
		[TestCase("<max_step_size>0.001</max_step_size>", 10)]
		[TestCase("<max_step_size>0.004</max_step_size>", 3)]
		[TestCase("<max_step_size>0</max_step_size>", 1)]
		[TestCase("<max_step_size>-0.001</max_step_size>", 1)]
		[TestCase("<max_step_size>1e40</max_step_size>", 1)]
		[TestCase("<max_step_size>0.1</max_step_size>", 1)]
		[TestCase("<max_step_size>0.00001</max_step_size>", 64)]
		public void WorldStep_HoldsForceAndAppliesImpulseOnce(string element, int steps)
		{
			var root = new SDFormat.Root();
			root.LoadSdfString($"<sdf version='1.11'><world name='w'><physics name='p' type='ode'>{element}</physics></world></sdf>");
			var body = Spawn("probe", Vector3.zero).AddComponent<Rigidbody>();
			body.useGravity = false;
			body.linearDamping = 0;
			Assert.That(PhysX5Native.SetSceneMaxStepSize(body, 0.001f), Is.EqualTo(PhysX5Native.Result.Ok));
			SDFormat.Import.Loader.ApplyWorldStep(root.Worlds[0], body.gameObject);
			body.AddForce(Vector3.right * 100, ForceMode.Force);
			body.AddForce(Vector3.up, ForceMode.Impulse);
			_physics.Simulate(0.01f);
			Assert.That(body.position.x, Is.EqualTo(0.005f * (steps + 1) / steps).Within(1e-5f));
			Assert.That(body.linearVelocity.y, Is.EqualTo(1f).Within(1e-5f));
			_physics.Simulate(0.01f);
			Assert.That(body.linearVelocity.x, Is.EqualTo(1f).Within(1e-5f));
			Assert.That(body.linearVelocity.y, Is.EqualTo(1f).Within(1e-5f));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void WorldStep_DisabledFirstArticulationDoesNotBlockSceneConfiguration(bool hasLiveSibling)
		{
			var root = new SDFormat.Root();
			root.LoadSdfString("<sdf version='1.12'><world name='w'><physics name='p' type='ode'>" +
				"<max_step_size>0.005</max_step_size></physics></world></sdf>");
			var world = Spawn("world", Vector3.zero);
			var disabled = Spawn("disabled", Vector3.zero);
			disabled.transform.SetParent(world.transform);
			disabled.AddComponent<ArticulationBody>().enabled = false;
			var body = Spawn("probe", Vector3.zero).AddComponent<Rigidbody>();
			if (hasLiveSibling)
			{
				body.transform.SetParent(world.transform);
			}
			body.useGravity = false;
			body.linearDamping = 0;
			Physics.SyncTransforms();
			var rootCount = _scene.rootCount;
			Assert.That(SDFormat.Import.Loader.ApplyWorldStep(root.Worlds[0], world), Is.EqualTo(0.005f));
			Assert.That(_scene.rootCount, Is.EqualTo(rootCount), "The temporary scene lookup actor must be removed.");
			body.AddForce(Vector3.right * 100);
			_physics.Simulate(0.01f);
			Assert.That(body.position.x, Is.EqualTo(0.0075f).Within(1e-5f));
		}

		[TestCase(float.NaN)]
		[TestCase(float.PositiveInfinity)]
		[TestCase(-0.001f)]
		public void InvalidSceneStep_DoesNotReplacePreviousNativeStep(float invalid)
		{
			var body = Spawn("probe", Vector3.zero).AddComponent<Rigidbody>();
			body.useGravity = false;
			body.linearDamping = 0;
			Assert.That(PhysX5Native.SetSceneMaxStepSize(body, 0.002f), Is.EqualTo(PhysX5Native.Result.Ok));
			Assert.That(PhysX5Native.SetSceneMaxStepSize(body, invalid), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			body.AddForce(Vector3.right * 100);
			_physics.Simulate(0.01f);
			Assert.That(body.position.x, Is.EqualTo(0.006f).Within(1e-5f));
		}

		[TestCase(float.NaN, 1f)]
		[TestCase(float.PositiveInfinity, 1f)]
		[TestCase(0f, 1f)]
		[TestCase(500f, float.NaN)]
		[TestCase(500f, float.PositiveInfinity)]
		[TestCase(500f, -1f)]
		public void InvalidCompliance_DoesNotReplaceExistingShapeOverride(float kp, float kd)
		{
			var floor = Spawn("floor", Vector3.down * 0.5f).AddComponent<BoxCollider>();
			floor.size = new Vector3(10, 1, 10);
			var wheel = Spawn("wheel", Vector3.up * 0.5f);
			var shape = wheel.AddComponent<SphereCollider>();
			var body = wheel.AddComponent<Rigidbody>();
			Physics.SyncTransforms();
			Assert.That(PhysX5Native.SetCompliantContact(shape, 500, 30), Is.EqualTo(PhysX5Native.Result.Ok));
			Assert.That(PhysX5Native.SetCompliantContact(shape, kp, kd), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			for (var i = 0; i < 100; ++i)
			{
				_physics.Simulate(0.001f);
			}
			Assert.That(body.position.y, Is.InRange(0.46f, 0.495f));
		}

		[Test]
		public void CompliantContact_DisabledShapeCannotBeConfiguredUntilReenabled()
		{
			var shape = Spawn("shape", Vector3.zero).AddComponent<BoxCollider>();
			shape.enabled = false;
			_physics.Simulate(0.01f);
			Assert.That(PhysX5Native.FindObject(shape), Is.EqualTo(PhysX5Native.ObjectKind.None));
			Assert.That(PhysX5Native.SetCompliantContact(shape, 500, 30), Is.EqualTo(PhysX5Native.Result.NotFound));
			shape.enabled = true;
			_physics.Simulate(0.01f);
			Assert.That(PhysX5Native.SetCompliantContact(shape, 500, 30), Is.EqualTo(PhysX5Native.Result.Ok));
		}

		[Test]
		public void RigidbodyAndCollider_MapToBodyAndShape()
		{
			var box = Spawn("box", new Vector3(0, 1, 0));
			var collider = box.AddComponent<BoxCollider>();
			var body = box.AddComponent<Rigidbody>();
			var floorCollider = Spawn("floor", Vector3.zero).AddComponent<BoxCollider>();
			_physics.Simulate(0.01f);

			Assert.That(PhysX5Native.FindObject(collider), Is.EqualTo(PhysX5Native.ObjectKind.Shape));
			Assert.That(PhysX5Native.FindObject(floorCollider), Is.EqualTo(PhysX5Native.ObjectKind.Shape));
			Assert.That(PhysX5Native.FindObject(body), Is.EqualTo(PhysX5Native.ObjectKind.Body));
			Assert.That(PhysX5Native.FindObject(box.transform), Is.EqualTo(PhysX5Native.ObjectKind.None),
				"a component without a backend object must not match");
		}

		[Test]
		public void ArticulationBodies_MapToLinks()
		{
			var root = Spawn("robot", Vector3.zero);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var child = new GameObject("link");
			child.transform.SetParent(root.transform, false);
			child.transform.localPosition = new Vector3(0, 0, 1);
			var childCollider = child.AddComponent<BoxCollider>();
			var childBody = child.AddComponent<ArticulationBody>();
			childBody.jointType = ArticulationJointType.RevoluteJoint;
			_physics.Simulate(0.01f);

			Assert.That(PhysX5Native.FindObject(rootBody), Is.EqualTo(PhysX5Native.ObjectKind.Link));
			Assert.That(PhysX5Native.FindObject(childBody), Is.EqualTo(PhysX5Native.ObjectKind.Link));
			Assert.That(PhysX5Native.FindObject(childCollider), Is.EqualTo(PhysX5Native.ObjectKind.Shape));
		}

		// A stack of boxes resting on a floor leaves a solver residual; more position iterations leave less. Only a stack
		// the solver cannot converge on with few iterations shows that reliably: with equal masses the residual of a
		// resting stack is a supporting impulse that does not shrink with iterations, and the first steps are a contact
		// transient that varies with the iteration count in no particular direction. A heavy box on top of light ones
		// (mass ratio 20) leaves a large residual with 4 iterations and a small one with 32, so the stack settles first
		// and the residual is averaged over the steps after that.
		[Test]
		public void SolverResidual_IsReportedAndShrinksWithIterations()
		{
			const int SettleSteps = 100;
			const int SampleSteps = 20;
			const float TopMass = 20f;
			float StackResidual(int positionIterations)
			{
				var floor = Spawn("floor", new Vector3(0, -0.5f, 0));
				floor.AddComponent<BoxCollider>().size = new Vector3(10, 1, 10);
				ArticulationBody top = null;
				for (var i = 0; i < 4; i++)
				{
					var box = Spawn("box" + i, new Vector3(0, 0.1f + 0.2f * i, 0));
					box.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
					top = box.AddComponent<ArticulationBody>();
					top.solverIterations = positionIterations;
					top.solverVelocityIterations = 1;
				}
				top.mass = TopMass;
				for (var i = 0; i < SettleSteps; i++)
				{
					_physics.Simulate(0.01f);
				}
				var positionRms = 0f;
				for (var i = 0; i < SampleSteps; i++)
				{
					_physics.Simulate(0.01f);
					Assert.That(PhysX5Native.GetSceneSolverResidual(top, out var scene), Is.EqualTo(PhysX5Native.Result.Ok));
					positionRms += scene.positionRms;
				}
				Assert.That(PhysX5Native.GetArticulationSolverResidual(top, out var own), Is.EqualTo(PhysX5Native.Result.Ok));
				Assert.That(own.positionMax, Is.EqualTo(0f), "a box articulation has no joints of its own");
				foreach (var go in _scene.GetRootGameObjects())
				{
					Object.DestroyImmediate(go);
				}
				return positionRms / SampleSteps;
			}

			var coarse = StackResidual(4);
			var fine = StackResidual(32);
			Assert.That(coarse, Is.GreaterThan(0f), "contacts of a stack leave a residual");
			Assert.That(fine, Is.LessThan(coarse), "more position iterations leave a smaller residual");
		}

		// Two overlapping free articulations push each other apart unless they share a collision group (how the SDF
		// import keeps a split-off island from colliding with the model it came from).
		[Test]
		public void SharedCollisionGroup_StopsArticulationsColliding([Values(false, true)] bool shared)
		{
			ArticulationBody MakeBox(string name, float x)
			{
				var go = Spawn(name, new Vector3(x, 5, 0));
				go.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
				var body = go.AddComponent<ArticulationBody>();
				body.useGravity = false;
				return body;
			}
			var a = MakeBox("a", 0f);
			var b = MakeBox("b", 0.1f);
			// before the first step: the backend objects exist as soon as the bodies are enabled
			if (shared)
			{
				Assert.That(PhysX5Native.ShareCollisionGroup(b, a), Is.EqualTo(PhysX5Native.Result.Ok));
			}
			for (var i = 0; i < 50; i++)
			{
				_physics.Simulate(0.01f);
			}
			var separation = b.transform.position.x - a.transform.position.x;
			if (shared)
			{
				Assert.That(separation, Is.EqualTo(0.1f).Within(1e-3f), "articulations sharing a group must pass through each other");
			}
			else
			{
				Assert.That(separation, Is.GreaterThan(0.19f), "overlapping articulations must push each other apart");
			}
		}

		[Test]
		public void SideChannel_VersionAndInvalidArgumentContracts()
		{
			Assert.That(PhysX5Native.Version, Is.GreaterThanOrEqualTo(5u),
				"CLOiSim relies on scene substeps (v4) and compliant contact (v5)");
			Assert.That(PhysX5Native.SetCompliantContact(null, 500, 30), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			Assert.That(PhysX5Native.EntityIdOf(null), Is.EqualTo(0UL));
			Assert.That(PhysX5Native.FindObject(null), Is.EqualTo(PhysX5Native.ObjectKind.None));

			var go = Spawn("probe", new Vector3(0, 5, 0));
			var body = go.AddComponent<ArticulationBody>();
			body.useGravity = false;

			var disabledGo = Spawn("disabled", new Vector3(1, 5, 0));
			var disabledBody = disabledGo.AddComponent<ArticulationBody>();
			disabledBody.enabled = false;
			_physics.Simulate(0.01f);

			Assert.That(PhysX5Native.FindObject(disabledBody), Is.EqualTo(PhysX5Native.ObjectKind.None),
				"disabled ArticulationBody has no live backend link");
			Assert.That(PhysX5Native.ShareCollisionGroup(null, body), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			Assert.That(PhysX5Native.ShareCollisionGroup(body, null), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			Assert.That(PhysX5Native.GetSceneSolverResidual(null, out _), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			Assert.That(PhysX5Native.GetSceneSolverResidual(go.transform, out _), Is.EqualTo(PhysX5Native.Result.NotFound));
			Assert.That(PhysX5Native.GetArticulationSolverResidual(null, out _), Is.EqualTo(PhysX5Native.Result.InvalidArgument));
			Assert.That(PhysX5Native.GetArticulationSolverResidual(disabledBody, out _), Is.EqualTo(PhysX5Native.Result.NotFound));
		}

		[Test]
		public void SharedCollisionGroup_IsIsolatedFromUnrelatedBodies()
		{
			ArticulationBody MakeBox(string name, float x)
			{
				var go = Spawn(name, new Vector3(x, 5, 0));
				go.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
				var body = go.AddComponent<ArticulationBody>();
				body.useGravity = false;
				return body;
			}

			var a = MakeBox("a", 0f);
			var b = MakeBox("b", 0.1f);
			var unrelated = MakeBox("unrelated", 0.22f); // overlaps b, not a

			Assert.That(PhysX5Native.ShareCollisionGroup(b, a), Is.EqualTo(PhysX5Native.Result.Ok));

			for (var i = 0; i < 50; i++)
			{
				_physics.Simulate(0.01f);
			}

			Assert.That(unrelated.transform.position.x - b.transform.position.x, Is.GreaterThan(0.19f),
				"unrelated articulation must still collide with b and push apart");
			Assert.That(b.transform.position.x, Is.LessThan(0.08f),
				"collision with unrelated body must push b leftward toward/through a");
			Assert.That(Mathf.Abs(a.transform.position.x), Is.LessThan(1e-3f),
				"a shares a group with b and must stay undisturbed as b passes through it");
		}

		[Test]
		public void SharedCollisionGroup_TransitiveAcrossMultipleIslands()
		{
			ArticulationBody MakeBox(string name, float x)
			{
				var go = Spawn(name, new Vector3(x, 5, 0));
				go.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
				var body = go.AddComponent<ArticulationBody>();
				body.useGravity = false;
				return body;
			}

			var a = MakeBox("a", 0f);
			var b = MakeBox("b", 0.05f);
			var c = MakeBox("c", 0.1f);

			Assert.That(PhysX5Native.ShareCollisionGroup(b, a), Is.EqualTo(PhysX5Native.Result.Ok));
			Assert.That(PhysX5Native.ShareCollisionGroup(c, b), Is.EqualTo(PhysX5Native.Result.Ok));

			for (var i = 0; i < 50; i++)
			{
				_physics.Simulate(0.01f);
			}

			Assert.That(b.transform.position.x - a.transform.position.x, Is.EqualTo(0.05f).Within(1e-3f));
			Assert.That(c.transform.position.x - a.transform.position.x, Is.EqualTo(0.1f).Within(1e-3f));
		}

		[Test]
		public void WheelJointPosition_AccumulatesContinuouslyPastPi()
		{
			var root = Spawn("chassis", new Vector3(0, 2, 0));
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var wheelGo = new GameObject("wheel");
			wheelGo.transform.SetParent(root.transform, false);
			wheelGo.transform.localPosition = new Vector3(0, 0, 0.5f);
			var wheel = wheelGo.AddComponent<ArticulationBody>();
			wheel.useGravity = false;
			wheel.angularDamping = 0f;
			wheel.jointFriction = 0f;
			wheel.jointType = ArticulationJointType.SphericalJoint;
			wheel.twistLock = ArticulationDofLock.FreeMotion;
			wheel.swingYLock = ArticulationDofLock.LockedMotion;
			wheel.swingZLock = ArticulationDofLock.LockedMotion;
			wheel.maxJointVelocity = 20f;
			wheel.xDrive = new ArticulationDrive
			{
				stiffness = 0f,
				damping = 100f,
				forceLimit = 1000f,
				targetVelocity = 360f, // 2*pi rad/s
			};

			for (var i = 0; i < 100; i++)
			{
				_physics.Simulate(0.01f);
			}

			Assert.That(wheel.jointPosition[0], Is.GreaterThan(4.5f),
				"PhysX 5 continuous wheel joint positions must accumulate past +pi instead of wrapping");
		}

		[Test]
		public void RegisteredIntegrations_IncludesPhysX5AndLogsWithoutError()
		{
			Assert.That(PhysX5Info.TryGetRegisteredIntegrations(out var infos), Is.True,
				"reflection on Physics.GetIntegrationInfos must stay working across Unity updates");
			Assert.That(infos, Is.Not.Empty);
			Assert.That(PhysX5Info.IsPhysX5Registered, Is.True);
			Assert.That(PhysX5Info.IsRegistered(0u), Is.False);

			LogAssert.Expect(LogType.Log, new Regex(@"Physics backend:.*PhysX 5"));
			PhysicsBackend.LogCurrent();
		}
	}

	// End-to-end CLOiSim integration tests for split-off articulation islands (Import.Util.ShareIslandCollisionGroup
	// and Helper.KinematicIslandFollower) running on the active PhysX 5 backend.
	[Category("PhysicsSimulation")]
	public class PhysX5IslandIntegrationTests
	{
		private static readonly MethodInfo ShareIslandMethod = typeof(SDFormat.Import.Util).GetMethod(
			"ShareIslandCollisionGroup", BindingFlags.Static | BindingFlags.NonPublic);
		private static readonly MethodInfo BaseAwakeMethod = typeof(SDFormat.Helper.Base).GetMethod(
			"Awake", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
		private static readonly MethodInfo LinkAwakeMethod = typeof(SDFormat.Helper.Link).GetMethod(
			"Awake", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			if (!PhysX5Info.IsActive)
			{
				Assert.Ignore("PhysX 5 is not the active backend.");
			}
			Assert.That(PhysX5Native.IsAvailable, Is.True);
			Assert.That(ShareIslandMethod, Is.Not.Null);
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
		}

		[TearDown]
		public void TearDown()
		{
			if (_scene.IsValid())
			{
				EditorSceneManager.ClosePreviewScene(_scene);
			}
		}

		private GameObject Spawn(in string name, in Vector3 position)
		{
			var go = new GameObject(name);
			SceneManager.MoveGameObjectToScene(go, _scene);
			go.transform.position = position;
			return go;
		}

		private (ArticulationBody parentBody, ArticulationBody islandBody) BuildOverlappingModelAndIsland(
			bool parentSelfCollide, bool islandSelfCollide)
		{
			var worldRoot = Spawn("world", Vector3.zero);

			var modelGo = new GameObject("robot_model");
			modelGo.transform.SetParent(worldRoot.transform, false);
			var modelHelper = modelGo.AddComponent<SDFormat.Helper.Model>();
			BaseAwakeMethod.Invoke(modelHelper, null);

			var parentLinkGo = new GameObject("arm_link");
			parentLinkGo.transform.SetParent(modelGo.transform, false);
			parentLinkGo.transform.position = new Vector3(0f, 5f, 0f);
			parentLinkGo.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
			var parentLinkHelper = parentLinkGo.AddComponent<SDFormat.Helper.Link>();
			parentLinkHelper.isSelfCollide = parentSelfCollide;
			LinkAwakeMethod.Invoke(parentLinkHelper, null);
			var parentBody = parentLinkGo.AddComponent<ArticulationBody>();
			parentBody.useGravity = false;

			var islandGo = new GameObject("hand_island");
			islandGo.transform.SetParent(worldRoot.transform, false);
			islandGo.transform.position = new Vector3(0.1f, 5f, 0f);
			islandGo.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
			var islandLinkHelper = islandGo.AddComponent<SDFormat.Helper.Link>();
			islandLinkHelper.isSelfCollide = islandSelfCollide;
			LinkAwakeMethod.Invoke(islandLinkHelper, null);
			var islandBody = islandGo.AddComponent<ArticulationBody>();
			islandBody.useGravity = false;

			return (parentBody, islandBody);
		}

		[Test]
		public void SpecifyPose_AtCapacity_ImpulseOnMountedTipMovesWholeArticulation()
		{
			var root = Spawn("root", Vector3.zero).AddComponent<ArticulationBody>();
			root.enabled = false;
			root.useGravity = false;
			root.linearDamping = 0;
			var mount = root;
			var tip = root;
			for (var i = 1; i < 64; ++i)
			{
				var link = Spawn($"link_{i}", Vector3.right * i * 0.01f);
				link.transform.SetParent(mount.transform, true);
				tip = link.AddComponent<ArticulationBody>();
				tip.enabled = false;
				tip.useGravity = false;
				tip.linearDamping = 0;
				if (i == 1)
				{
					mount = tip;
				}
			}

			SDFormat.Import.Util.SpecifyPose(root.gameObject, islandCandidates:
				new Dictionary<ArticulationBody, Transform> { [mount] = root.transform });
			Assert.That(mount.isRoot, Is.False);
			Assert.That(mount.GetComponent<SDFormat.Helper.KinematicIslandFollower>(), Is.Null);
			root.WakeUp();
			tip.AddForce(Vector3.right * 64f, ForceMode.Impulse);
			_physics.Simulate(0.01f);
			Assert.That(root.linearVelocity.x, Is.EqualTo(1f).Within(0.01f));
			Assert.That(tip.linearVelocity.x, Is.EqualTo(root.linearVelocity.x).Within(0.01f));
		}

		[Test]
		public void ShareIslandCollisionGroup_WhenEitherSideDisablesSelfCollide_PreventsCollision(
			[Values(false, true)] bool islandSelfCollide)
		{
			var (parentBody, islandBody) = BuildOverlappingModelAndIsland(
				parentSelfCollide: !islandSelfCollide,
				islandSelfCollide: islandSelfCollide);

			ShareIslandMethod.Invoke(null, new object[] { parentBody.transform, islandBody.transform });

			for (var i = 0; i < 50; i++)
			{
				_physics.Simulate(0.01f);
			}

			Assert.That(islandBody.transform.position.x - parentBody.transform.position.x, Is.EqualTo(0.1f).Within(1e-3f),
				"when either side disables self-collision, ShareIslandCollisionGroup must prevent model-island collision");
		}

		[Test]
		public void ShareIslandCollisionGroup_WhenBothSidesSelfCollide_LogsWarningAndKeepsColliding()
		{
			var (parentBody, islandBody) = BuildOverlappingModelAndIsland(
				parentSelfCollide: true,
				islandSelfCollide: true);

			LogAssert.Expect(LogType.Warning, new Regex(@"both have self-colliding links"));
			ShareIslandMethod.Invoke(null, new object[] { parentBody.transform, islandBody.transform });

			for (var i = 0; i < 50; i++)
			{
				_physics.Simulate(0.01f);
			}

			Assert.That(islandBody.transform.position.x - parentBody.transform.position.x, Is.GreaterThan(0.19f),
				"when both sides have self-colliding links, ShareIslandCollisionGroup must warn and leave collisions enabled");
		}

		[Test]
		public void KinematicIslandFollower_WithSharedGroup_TracksParentAndPushesExternalBody()
		{
			var parentGo = Spawn("arm_link", new Vector3(0f, 5f, 0f));
			parentGo.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
			var parentBody = parentGo.AddComponent<ArticulationBody>();
			parentBody.useGravity = false;
			parentBody.linearDamping = 0f;
			parentBody.angularDamping = 0f;
			parentBody.linearVelocity = new Vector3(1f, 0f, 0f);

			var islandGo = Spawn("hand_island", new Vector3(0.1f, 5f, 0f));
			islandGo.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
			var islandBody = islandGo.AddComponent<ArticulationBody>();
			islandBody.useGravity = false;
			islandBody.linearDamping = 0f;
			islandBody.angularDamping = 0f;

			Assert.That(PhysX5Native.ShareCollisionGroup(islandBody, parentBody), Is.EqualTo(PhysX5Native.Result.Ok));

			var follower = islandGo.AddComponent<SDFormat.Helper.KinematicIslandFollower>();
			follower.Initialize(parentGo.transform, new Vector3(0.1f, 0f, 0f), Quaternion.identity);

			var externalGo = Spawn("target_box", new Vector3(0.45f, 5f, 0f));
			externalGo.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.2f);
			var externalBody = externalGo.AddComponent<ArticulationBody>();
			externalBody.useGravity = false;
			externalBody.linearDamping = 0f;
			externalBody.angularDamping = 0f;

			for (var i = 0; i < 45; i++)
			{
				follower.Follow();
				_physics.Simulate(0.01f);
			}

			Assert.That(parentBody.transform.position.x, Is.GreaterThan(0.35f),
				"parent link must advance unimpeded by its overlapping split-off island");
			Assert.That(parentBody.linearVelocity.x, Is.GreaterThan(0.9f),
				"shared collision group must prevent the overlapping island from slowing the parent");
			Assert.That(islandBody.transform.position.x, Is.EqualTo(parentBody.transform.position.x + 0.1f).Within(0.03f),
				"KinematicIslandFollower must keep the island aligned with the parent link");
			Assert.That(externalBody.transform.position.x, Is.GreaterThan(0.50f),
				"moving split-off island must still collide with and push external objects");
		}
	}

	// Shared helpers of the drive tests: CLOiSim revolute joints are 1-DOF spherical joints, so the drive sits on the
	// axis of the only unlocked DOF.
	internal static class DriveAxis
	{
		public static ArticulationDrive Get(ArticulationBody b)
			=> b.twistLock != ArticulationDofLock.LockedMotion ? b.xDrive : b.swingYLock != ArticulationDofLock.LockedMotion ? b.yDrive : b.zDrive;

		public static void Set(ArticulationBody b, ArticulationDrive d)
		{
			if (b.twistLock != ArticulationDofLock.LockedMotion) b.xDrive = d;
			else if (b.swingYLock != ArticulationDofLock.LockedMotion) b.yDrive = d;
			else b.zDrive = d;
		}
	}

	// A reset (immovable root teleported, drive and joint state written back) must not keep a later drive target
	// change from taking effect, also when the reset rebuilds the articulation (immovable toggled).
	[Category("PhysicsSimulation")]
	public class DriveTargetAfterResetTests
	{
		private const float Step = 0.01f;
		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
		}

		[TearDown]
		public void TearDown()
		{
			EditorSceneManager.ClosePreviewScene(_scene);
		}

		[Test]
		public void TargetStep_IsFollowedAfterEveryReset([Values(false, true)] bool toggleImmovable)
		{
			var root = new GameObject("robot");
			SceneManager.MoveGameObjectToScene(root, _scene);
			root.transform.position = new Vector3(0, 2, 0);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var link = new GameObject("knee");
			link.transform.SetParent(root.transform, false);
			link.transform.localPosition = new Vector3(0, -0.2f, 0);
			var capsule = link.AddComponent<CapsuleCollider>();
			capsule.height = 0.4f;
			capsule.radius = 0.05f;
			var body = link.AddComponent<ArticulationBody>();
			body.mass = 3f;
			body.anchorPosition = new Vector3(0, 0.2f, 0);
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint
			{
				Type = SDFormat.JointType.Revolute,
				Axis = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 1, 0), Lower = -0.1, Upper = 2.5, Effort = 300 }
			});
			var drive0 = DriveAxis.Get(body);
			drive0.stiffness = 50f; // per degree
			drive0.damping = 2f;
			drive0.forceLimit = 300f;
			drive0.target = 0f;
			DriveAxis.Set(body, drive0);
			_physics.Simulate(Step);

			// step 0.5 rad towards the side with more range
			var limits = DriveAxis.Get(body);
			var sign = (limits.upperLimit - limits.target) >= (limits.target - limits.lowerLimit) ? 1f : -1f;
			var targetDeg = sign * 0.5f * Mathf.Rad2Deg;
			for (var rep = 0; rep < 4; rep++)
			{
				if (toggleImmovable)
				{
					rootBody.immovable = false;
					_physics.Simulate(1e-6f);
				}
				rootBody.immovable = true;
				rootBody.TeleportRoot(new Vector3(0, 2, 0), Quaternion.identity);
				DriveAxis.Set(body, drive0);
				body.jointPosition = new ArticulationReducedSpace(0f);
				body.jointVelocity = new ArticulationReducedSpace(0f);
				_physics.Simulate(1e-6f);

				for (var s = 0; s < 50; s++) _physics.Simulate(Step);
				var drive = DriveAxis.Get(body);
				drive.target = targetDeg;
				DriveAxis.Set(body, drive);
				for (var s = 0; s < 150; s++) _physics.Simulate(Step);

				Assert.That(body.jointPosition[0], Is.EqualTo(targetDeg * Mathf.Deg2Rad).Within(0.05f), $"reset {rep}: the knee did not follow the new target");
			}
		}
	}

	// Static friction (mu = 1) holds a pushed box, as a Rigidbody and as an ArticulationBody.
	[Category("PhysicsSimulation")]
	public class StaticFrictionTests
	{
		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
		}

		[TearDown]
		public void TearDown()
		{
			EditorSceneManager.ClosePreviewScene(_scene);
		}

		[Test]
		public void PushedBox_StaysUnderStaticFriction([Values(false, true)] bool articulation, [Values(0.01f, 0.002f)] float dt)
		{
			var material = new PhysicsMaterial { staticFriction = 1f, dynamicFriction = 1f, frictionCombine = PhysicsMaterialCombine.Average };
			var floor = new GameObject("floor");
			SceneManager.MoveGameObjectToScene(floor, _scene);
			floor.transform.position = new Vector3(0, -0.5f, 0);
			var floorCollider = floor.AddComponent<BoxCollider>();
			floorCollider.size = new Vector3(20, 1, 20);
			floorCollider.sharedMaterial = material;

			var box = new GameObject("box");
			SceneManager.MoveGameObjectToScene(box, _scene);
			box.transform.position = new Vector3(0, 0.05f, 0);
			var collider = box.AddComponent<BoxCollider>();
			collider.size = new Vector3(0.2f, 0.1f, 0.1f);
			collider.sharedMaterial = material;
			const float mass = 10f;
			System.Action<Vector3> push;
			System.Func<Vector3> position;
			if (articulation)
			{
				var b = box.AddComponent<ArticulationBody>();
				b.mass = mass;
				push = f => b.AddForce(f);
				position = () => b.transform.position;
			}
			else
			{
				var b = box.AddComponent<Rigidbody>();
				b.mass = mass;
				push = f => b.AddForce(f);
				position = () => b.position;
			}

			for (var i = 0; i < Mathf.RoundToInt(0.5f / dt); i++) _physics.Simulate(dt); // settle
			var start = position();
			foreach (var ratio in new[] { 0.3f, 0.6f, 0.9f }) // horizontal force / weight, all below mu
			{
				for (var i = 0; i < Mathf.RoundToInt(1f / dt); i++)
				{
					push(new Vector3(ratio * mass * 9.81f, 0, 0));
					_physics.Simulate(dt);
				}
				Assert.That((position() - start).x, Is.LessThan(0.01f), $"the box slid at F/mg = {ratio}");
			}
		}
	}

	// A drive cannot exert more than its force limit: a stiff drive limited to tau accelerates a hinged arm at
	// tau / I at most.
	[Category("PhysicsSimulation")]
	public class DriveForceLimitTests
	{
		private Scene _scene;
		private PhysicsScene _physics;

		[SetUp]
		public void SetUp()
		{
			_scene = EditorSceneManager.NewPreviewScene();
			_physics = _scene.GetPhysicsScene();
		}

		[TearDown]
		public void TearDown()
		{
			EditorSceneManager.ClosePreviewScene(_scene);
		}

		[Test]
		public void ForceLimit_BoundsDriveTorque([Values(2f, 5f)] float forceLimit, [Values(0.01f, 0.002f)] float dt)
		{
			var root = new GameObject("root");
			SceneManager.MoveGameObjectToScene(root, _scene);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;

			var arm = new GameObject("arm");
			arm.transform.SetParent(root.transform, false);
			var box = arm.AddComponent<BoxCollider>();
			box.size = new Vector3(0.05f, 0.05f, 0.05f);
			box.center = new Vector3(0, 0, 0.5f); // hinge at the link origin, the mass 0.5 m out
			var body = arm.AddComponent<ArticulationBody>();
			body.mass = 2f;
			SDFormat.Implement.Joint.MakeJoint(body, new SDFormat.Joint
			{
				Type = SDFormat.JointType.Revolute,
				Axis = new SDFormat.JointAxis { Xyz = new SDFormat.Math.Vector3d(0, 1, 0), Lower = -3, Upper = 3 }
			});
			body.linearDamping = 0f;
			body.angularDamping = 0f;
			var drive = DriveAxis.Get(body);
			drive.stiffness = 1000f;
			drive.damping = 0f;
			drive.forceLimit = forceLimit;
			drive.target = 0f;
			DriveAxis.Set(body, drive);
			_physics.Simulate(dt);

			// I about the hinge = m r^2 = 0.5 kg m^2: a saturated drive turns the arm by 0.5 (limit / I) t^2.
			drive.target = 1f * Mathf.Rad2Deg;
			DriveAxis.Set(body, drive);
			const float t = 0.25f;
			for (var i = 0; i < Mathf.RoundToInt(t / dt); i++) _physics.Simulate(dt);
			var expected = 0.5f * forceLimit / 0.5f * t * t;
			Assert.That(Mathf.Abs(body.jointPosition[0]), Is.EqualTo(expected).Within(0.2f * expected + 0.02f));
		}
	}
}

/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace CLOiSim.Tests.EditMode
{
	// sample_resources/worlds/sdformat_test.world, loaded through RootLoader as CLOiSim loads a world. It covers
	// what sdformat-sharp 16.1.0 and the resource fixes that came with it change for CLOiSim; each model.sdf
	// header says what it checks. sample_resources is looked up next to this repository;
	// CLOISIM_SAMPLE_RESOURCES overrides the location.
	internal static class SdformatSample
	{
		public const string WorldFile = "sdformat_test.world";

		private static SDFormat.World _world;

		public static string Directory
		{
			get
			{
				var env = Environment.GetEnvironmentVariable("CLOISIM_SAMPLE_RESOURCES");
				var dir = string.IsNullOrEmpty(env)
					? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "sample_resources"))
					: env;
				if (!File.Exists(Path.Combine(dir, "worlds", WorldFile)))
				{
					Assert.Ignore($"{WorldFile} not found under {dir}; set CLOISIM_SAMPLE_RESOURCES to the sample_resources directory");
				}
				return dir;
			}
		}

		public static SDFormat.World World
		{
			get
			{
				if (_world == null)
				{
					var dir = Directory;
					var loader = new SDFormat.RootLoader();
					loader.fileDefaultPaths.Add(dir);
					loader.modelDefaultPaths.Add(Path.Combine(dir, "models"));
					loader.worldDefaultPaths.Add(Path.Combine(dir, "worlds"));
					loader.UpdateResourceModelTable();
					Assert.That(loader.DoParse(out _world, out _, WorldFile), Is.True, $"RootLoader could not load {WorldFile}");
				}
				return _world;
			}
		}

		public static SDFormat.Model Model(string name)
		{
			var model = World.ModelByName(name);
			Assert.That(model, Is.Not.Null, $"model '{name}' is missing from {WorldFile}");
			return model;
		}

		public static T GetField<T>(object target, string fieldName)
		{
			for (var type = target.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
				if (field != null)
				{
					return (T)field.GetValue(target);
				}
			}
			Assert.Fail($"{target.GetType().Name}.{fieldName} not found");
			return default;
		}

		/// <summary>A standalone model given as SDF text, loaded through sdformat-sharp directly.</summary>
		public static SDFormat.Model LoadModelString(string sdf, out IReadOnlyList<SDFormat.SdfError> warnings)
		{
			var root = new SDFormat.Root();
			var errors = root.LoadSdfString(sdf);
			Assert.That(errors.Where(e => e.HasError).Select(e => e.Message), Is.Empty);
			warnings = root.Warnings;
			Assert.That(root.StandaloneModel, Is.Not.Null);
			return root.StandaloneModel;
		}
	}

	public class SdformatSampleResourceTests
	{
		private readonly List<Object> _created = new();
		private FieldInfo _mainInstanceField;
		private object _savedMainInstance;

		[TearDown]
		public void TearDown()
		{
			if (_mainInstanceField != null)
			{
				_mainInstanceField.SetValue(null, _savedMainInstance);
				_mainInstanceField = null;
			}

			foreach (var obj in _created)
			{
				if (obj != null)
				{
					Object.DestroyImmediate(obj);
				}
			}
			_created.Clear();
		}

		private T Track<T>(T obj) where T : Object
		{
			_created.Add(obj);
			return obj;
		}

		// world / model / link, as Import builds it: the device name walks up to the root.
		private GameObject CreateLinkObject()
		{
			var world = Track(new GameObject("world"));
			var model = new GameObject("sdformat_test_sensors");
			model.transform.SetParent(world.transform, false);
			var link = new GameObject("link");
			link.transform.SetParent(model.transform, false);
			return link;
		}

		private static SDFormat.Sensor Sensor(string name)
		{
			var link = SdformatSample.Model("sdformat_test_sensors").Links.Single();
			var sensor = link.Sensors.FirstOrDefault(s => s.Name == name);
			Assert.That(sensor, Is.Not.Null, $"sensor '{name}' is missing");
			return sensor;
		}

		// Noise applied to zeros: the sample statistics must match the SDF parameters.
		private static (double mean, double stddev) Sample(SensorDevices.Noise noise)
		{
			var data = new double[20000];
			noise.Apply<double>(data);
			var mean = data.Average();
			var variance = data.Sum(v => (v - mean) * (v - mean)) / (data.Length - 1);
			return (mean, Math.Sqrt(variance));
		}

		[TestCase("worlds/sdformat_test.world")]
		[TestCase("models/sdformat_test_sensors/model.sdf")]
		[TestCase("models/sdformat_test_wheel/model.sdf")]
		[TestCase("models/sdformat_test_obstacle/model.sdf")]
		public void SampleFile_FollowsTheSdfSpec(string relativePath)
		{
			var path = Path.Combine(SdformatSample.Directory, relativePath);
			var parser = new SDFormat.SdfParser();
			var (root, errors) = parser.Parse(File.ReadAllText(path));

			Assert.That(root, Is.Not.Null);
			Assert.That(errors.Where(e => e.HasError).Select(e => e.Message), Is.Empty);
			Assert.That(parser.Warnings.Select(w => w.Message), Is.Empty, "elements or attributes the SDF spec does not define");
		}

		[Test]
		public void Camera_ImageNoise_ReachesTheNoiseShader()
		{
			var sensor = Sensor("camera");
			Assert.That(sensor.Camera, Is.Not.Null);
			var noise = sensor.Camera.ImageNoise;
			Assert.That(noise.Type, Is.EqualTo(SDFormat.NoiseType.Gaussian), "<noise><type> (child element) was not read");
			Assert.That(noise.Mean, Is.EqualTo(0.01).Within(1e-12));
			Assert.That(noise.StdDev, Is.EqualTo(0.07).Within(1e-12));

			var device = SDFormat.Implement.Sensor.AddCamera(CreateLinkObject(), sensor.Camera, sensor.RawPose);

			var material = SdformatSample.GetField<Material>(device, "_noiseMaterial");
			Assert.That(material, Is.Not.Null, "camera noise was not set up");
			Track(material);
			Assert.That(material.GetFloat("_Mean"), Is.EqualTo(0.01f).Within(1e-6f));
			Assert.That(material.GetFloat("_StdDev"), Is.EqualTo(0.07f).Within(1e-6f));
		}

		[Test]
		public void Lidar_RangeNoise_ReachesTheDevice()
		{
			var sensor = Sensor("lidar");
			// Import.Sensor handles both spellings of the GPU lidar type.
			Assert.That(sensor.TypeStr, Is.EqualTo("gpu_lidar"));
			Assert.That(sensor.Lidar, Is.Not.Null);
			Assert.That(sensor.Lidar.RangeNoise.Type, Is.EqualTo(SDFormat.NoiseType.Gaussian), "<noise><type> (child element) was not read");

			var device = SDFormat.Implement.Sensor.AddLidar(CreateLinkObject(), sensor.Lidar);

			var noise = SdformatSample.GetField<SensorDevices.Noise>(device, "_noise");
			Assert.That(noise, Is.Not.Null, "lidar noise was not set up");
			var (mean, stddev) = Sample(noise);
			Assert.That(mean, Is.EqualTo(0).Within(0.001));
			Assert.That(stddev, Is.EqualTo(0.02).Within(0.001));
		}

		[Test]
		public void Gps_PositionAndVelocityNoise_ReachTheDevice()
		{
			var sensor = Sensor("gps");
			Assert.That(sensor.TypeStr, Is.EqualTo("gps"));
			Assert.That(sensor.NavSat, Is.Not.Null, "type='gps' did not load its <gps> block");

			// The editor calls Reset() when a component is added; GPS.OnReset() needs the link set in OnAwake(), which
			// EditMode does not run. Not a runtime path.
			LogAssert.Expect(LogType.Exception, new Regex("NullReferenceException"));
			var device = SDFormat.Implement.Sensor.AddNavSat(CreateLinkObject(), sensor.NavSat);

			var position = SdformatSample.GetField<SensorDevices.SensorNoiseChannels>(device, "_positionNoise");
			var velocity = SdformatSample.GetField<SensorDevices.SensorNoiseChannels>(device, "_velocityNoise");
			var expected = new (string name, SensorDevices.SensorNoiseChannels channels, string key, double stddev)[]
			{
				("position horizontal", position, "horizontal", 1.5),
				("position vertical", position, "vertical", 2.5),
				("velocity horizontal", velocity, "horizontal", 0.1),
				("velocity vertical", velocity, "vertical", 0.2),
			};
			foreach (var (name, channels, key, stddev) in expected)
			{
				var noise = channels[key];
				Assert.That(noise, Is.Not.Null, $"GPS {name} noise was not set up");
				Assert.That(Sample(noise).stddev, Is.EqualTo(stddev).Within(stddev * 0.05), $"GPS {name} stddev");
			}
		}

		// Implement.Road parents roads to Main.RoadsRoot.
		private GameObject UseRoadsRoot()
		{
			_mainInstanceField = typeof(Main).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static);
			Assert.That(_mainInstanceField, Is.Not.Null);
			_savedMainInstance = _mainInstanceField.GetValue(null);

			var main = Track(new GameObject("main")).AddComponent<Main>();
			var roadsRoot = Track(new GameObject("Roads"));
			var roadsRootField = typeof(Main).GetField("_roadsRoot", BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.That(roadsRootField, Is.Not.Null);
			roadsRootField.SetValue(main, roadsRoot);
			_mainInstanceField.SetValue(null, main);
			return roadsRoot;
		}

		[Test]
		public void Road_IsNamedByItsNameAttribute()
		{
			var roadsRoot = UseRoadsRoot();
			var roadElement = SDFormat.Extensions.GetElements(SdformatSample.World.Element, "road").Single();

			var road = SDFormat.Implement.Road.Generate(roadElement);

			Assert.That(road.name, Is.EqualTo("sdformat_test_road"));
			Assert.That(road.transform.parent, Is.SameAs(roadsRoot.transform));
		}

		// The form lawn_ground's worlds used: SDF has no <name> child in <road>, so the road was unnamed.
		[Test]
		public void Road_WithNameChildElement_GetsTheDefaultName()
		{
			UseRoadsRoot();
			var parser = new SDFormat.SdfParser();
			var (root, _) = parser.Parse(
				"<sdf version='1.6'><world name='w'><road><name>house1_road</name><width>1</width>" +
				"<point>0 0 0</point><point>1 0 0</point></road></world></sdf>");
			var roadElement = SDFormat.Extensions.GetElements(root.FindElement("world"), "road").Single();

			var road = SDFormat.Implement.Road.Generate(roadElement);

			Assert.That(road.name, Is.EqualTo("road"));
			Assert.That(parser.Warnings.Select(w => w.Message), Has.Some.Contains("name"));
		}

		// lgrs_resource/worlds/L9S_*.world had <static>1</static> directly under <link>. SDF ignores it, so removing it
		// must leave everything CLOiSim reads unchanged: the obstacle stays dynamic.
		[Test]
		public void Obstacle_WithoutLinkStatic_LoadsLikeTheOldForm()
		{
			var model = SdformatSample.Model("sdformat_test_obstacle");
			var link = model.Links.Single();

			var oldModel = SdformatSample.LoadModelString(
				File.ReadAllText(Path.Combine(SdformatSample.Directory, "models/sdformat_test_obstacle/model.sdf"))
					.Replace("<kinematic>0</kinematic>", "<kinematic>0</kinematic>\n    <static>1</static>"),
				out var oldWarnings);
			var oldLink = oldModel.Links.Single();

			Assert.That(oldWarnings.Select(w => w.Message), Has.Some.Contains("static"), "the old form must still be the one with a link-level <static>");
			Assert.That(model.Static, Is.False);
			Assert.That(oldModel.Static, Is.EqualTo(model.Static));
			Assert.That(oldLink.Kinematic, Is.EqualTo(link.Kinematic));
			Assert.That(oldLink.EnableGravity, Is.EqualTo(link.EnableGravity));
			Assert.That(oldLink.Inertial.Mass, Is.EqualTo(link.Inertial.Mass));
			Assert.That(link.Inertial.Mass, Is.EqualTo(1.0));
		}
	}

	// Drives the sample wheel joint like MicomPlugin does (Motor.SetTargetVelocity + Run every physics step) in a
	// preview scene, with the CLOi_Serving values inside <axis> (now) and directly under <joint> (before the fix,
	// where SDF ignores them). Each test builds its bodies in its own scene and closes the whole scene afterwards
	// (see PhysicsSimulationSmokeTests).
	[Category("PhysicsSimulation")]
	public class SdformatSampleWheelDriveTests
	{
		private const float Step = 0.01f;
		private const float TargetSpeed = 10f; // rad/s, 1 m/s on the 0.1 m CLOi_Serving wheel

		// The CLOi_Serving wheel joint before the fix: <limit> and <dynamics> directly under <joint>.
		private const string OldFormModel =
			"<sdf version='1.6'><model name='old_wheel'>" +
			"<link name='base_link'/><link name='wheel'/>" +
			"<joint name='wheel_joint' type='revolute'><parent>base_link</parent><child>wheel</child>" +
			"<axis><xyz>0 0 1</xyz></axis>" +
			"<limit><effort>50</effort></limit>" +
			"<dynamics><friction>0.001</friction><damping>12</damping></dynamics>" +
			"</joint></model></sdf>";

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

		private static SDFormat.Joint NewFormJoint() =>
			SdformatSample.Model("sdformat_test_wheel").Joints.Single();

		private static SDFormat.Joint OldFormJoint()
		{
			var model = SdformatSample.LoadModelString(OldFormModel, out _);
			return model.Joints.Single();
		}

		// Porter_wheel (1.5 kg, izz 0.004) on an immovable chassis, without gravity.
		private (ArticulationBody wheel, Motor motor) BuildWheel(SDFormat.Joint joint)
		{
			var root = new GameObject("chassis");
			SceneManager.MoveGameObjectToScene(root, _scene);
			var rootBody = root.AddComponent<ArticulationBody>();
			rootBody.immovable = true;
			rootBody.useGravity = false;

			var wheel = new GameObject("wheel");
			wheel.transform.SetParent(root.transform, false);
			var body = wheel.AddComponent<ArticulationBody>();
			body.useGravity = false;
			body.anchorRotation = Quaternion.identity;
			body.mass = 1.5f;
			body.automaticCenterOfMass = false;
			body.centerOfMass = Vector3.zero;
			body.automaticInertiaTensor = false;
			body.inertiaTensor = Vector3.one * 0.004f;
			body.inertiaTensorRotation = Quaternion.identity;
			SDFormat.Implement.Joint.MakeJoint(body, joint);

			return (body, new Motor(wheel));
		}

		/// <summary>
		/// Wheel speed in the driven direction (rad/s; negative when the load turns the wheel backwards) after driving
		/// for <paramref name="seconds"/> against a constant load torque, and the time it took to first reach 90% of the
		/// target. The load is a joint-space torque against the direction the motor turns the wheel in the first step.
		/// </summary>
		private (float speed, float riseTime) Drive(ArticulationBody wheel, Motor motor, float loadTorque, float seconds = 2f)
		{
			var riseTime = float.NaN;
			var direction = 0f;
			var steps = Mathf.RoundToInt(seconds / Step);
			for (var i = 0; i < steps; i++)
			{
				motor.SetTargetVelocity(TargetSpeed * Mathf.Rad2Deg);
				motor.Run(Step);
				wheel.jointForce = new ArticulationReducedSpace(-direction * loadTorque);

				_physics.Simulate(Step);

				if (direction == 0f)
				{
					direction = Mathf.Sign(wheel.jointVelocity[0]);
					Assert.That(Mathf.Abs(wheel.jointVelocity[0]), Is.GreaterThan(0f), "the motor did not turn the wheel");
				}
				if (float.IsNaN(riseTime) && wheel.jointVelocity[0] * direction >= 0.9f * TargetSpeed)
				{
					riseTime = (i + 1) * Step;
				}
			}
			return (wheel.jointVelocity[0] * direction, riseTime);
		}

		private static void Report(string config, float load, (float speed, float riseTime) result) =>
			TestContext.Out.WriteLine(
				$"{config}: load {load,4:F0} N*m -> {result.speed,6:F2} rad/s (target {TargetSpeed}), 90% after {result.riseTime:F2} s");

		[Test]
		public void AxisLimitAndDynamics_SetAForceDriveWithTheTorqueLimit()
		{
			var joint = NewFormJoint();
			Assert.That(joint.Axis.Effort, Is.EqualTo(50));
			Assert.That(joint.Axis.Damping, Is.EqualTo(12));
			Assert.That(joint.Axis.Friction, Is.EqualTo(0.001));

			var (wheel, motor) = BuildWheel(joint);
			var drive = motor.GetDrive();

			Assert.That(drive.damping, Is.EqualTo(12f));
			Assert.That(drive.forceLimit, Is.EqualTo(50f));
			Assert.That(wheel.jointFriction, Is.EqualTo(0.001f).Within(1e-7f));
			Assert.That(motor.DriveType, Is.EqualTo(ArticulationDriveType.Force));
		}

		[Test]
		public void JointLevelLimitAndDynamics_AreIgnored_SoTheMotorFallsBackToAVelocityDrive()
		{
			var joint = OldFormJoint();
			Assert.That(joint.Axis.Damping, Is.EqualTo(0));
			Assert.That(double.IsPositiveInfinity(joint.Axis.Effort), Is.True);

			var (_, motor) = BuildWheel(joint);
			var drive = motor.GetDrive();

			Assert.That(drive.damping, Is.EqualTo(0f));
			Assert.That(drive.forceLimit, Is.EqualTo(float.MaxValue));
			Assert.That(motor.DriveType, Is.EqualTo(ArticulationDriveType.Velocity));
		}

		[TestCase(0f)]
		[TestCase(5f)]
		[TestCase(20f)]
		public void AxisValues_TrackTheTargetSpeed_BelowTheTorqueLimit(float load)
		{
			var (wheel, motor) = BuildWheel(NewFormJoint());

			var result = Drive(wheel, motor, load);
			Report("axis (now)", load, result);

			Assert.That(result.speed, Is.EqualTo(TargetSpeed).Within(TargetSpeed * 0.05f));
		}

		[Test]
		public void AxisValues_LoseTheTargetSpeedAboveTheTorqueLimit()
		{
			var (wheel, motor) = BuildWheel(NewFormJoint());

			var result = Drive(wheel, motor, 80f);
			Report("axis (now)", 80f, result);

			// 80 N*m against at most 50 N*m from the drive: the load turns the wheel backwards.
			Assert.That(result.speed, Is.LessThan(0f), "an 80 N*m load is above the 50 N*m <effort> limit");
		}

		[TestCase(0f)]
		[TestCase(5f)]
		[TestCase(20f)]
		[TestCase(80f)]
		public void JointLevelValues_TrackTheTargetSpeed_WithoutATorqueLimit(float load)
		{
			var (wheel, motor) = BuildWheel(OldFormJoint());

			var result = Drive(wheel, motor, load);
			Report("joint-level (before)", load, result);

			Assert.That(result.speed, Is.EqualTo(TargetSpeed).Within(TargetSpeed * 0.05f));
		}
	}
}

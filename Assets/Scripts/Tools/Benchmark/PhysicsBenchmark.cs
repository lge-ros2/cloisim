/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

// Editor only: the benchmark runs through PhysicsBenchmarkRunner (-executeMethod), never in a player build.
#if UNITY_EDITOR

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CLOiSim.Diagnostics;
using Lge.PhysicsBackend.PhysX5;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Stopwatch = System.Diagnostics.Stopwatch;
using messages = cloisim.msgs;
using IslandFollower = SDFormat.Helper.KinematicIslandFollower;

// Physics benchmark of articulated robots loaded through the normal world pipeline.
// Inactive unless the process is started with "-physicsBenchmark <outputDir>" (see scripts/run-physics-benchmark.sh).
// Once the world is loaded it takes over stepping (SimulationMode.Script), runs every scenario for every timestep and
// solver iteration combination, writes one CSV row per run and quits.
// Every run starts from the same state: the model's own pose and drive targets (not wherever loading left the robot),
// after a quiet phase fixed in the air that leaves no contact or solver state of the previous run behind.
//
// Optional arguments:
//   -benchModel <prefix>        root models whose name starts with it are measured (default CLOiD_B7)
//   -benchScenarios <a,b,...>   stand, drop, hang_step, gain_sweep (optional: stand_centered, straight, turn)
//   -benchDts <s,s,...>         timesteps in seconds (default 0.01,0.005,0.002,0.001)
//   -benchIterations <PxV,...>  position x velocity iterations (default 10x5,4x1,32x8)
//   -benchStandSeconds <s>      duration of the stand scenario (default 10)
//   -benchTag <text>            free text copied into every row
//   -benchLoadTimeout <s>       give up when the world has not loaded after this long (default 600)
//   -benchWorldDir <dir>        directory searched first for the -world file (the editor ignores CLOISIM_WORLD_PATH)
//   -benchNoSleep               sleepThreshold 0 on every robot root (the articulation never sleeps)
//   -benchNoIslandCollision     disables the colliders of the islands split off by the import (hands)
//   -benchBoxFeet               replaces each foot mesh collider with a box of its local bounds (isolates mesh contacts)
public class PhysicsBenchmark : MonoBehaviour
{
	private const string LogPrefix = "[PhysicsBenchmark] ";
	private const float WorldLoadTimeoutSeconds = 600f;         // -benchLoadTimeout overrides
	private const float StepSize = 0.5f;                        // hang_step: knee step (rad)
	private const float DivergedJointError = 1.0f;              // rad
	private const float DivergedJointVelocity = 200f;           // rad/s
	private static readonly float[] GainFactors = { 1f, 2f, 4f, 8f, 16f };
	private const float QuiesceLift = 2f;                       // m: height above the start pose while quiescing
	private const float QuiesceSeconds = 0.2f;
	private const float FallTiltDeg = 45f;                      // stand: pelvis tilt counted as a fall

	// One driven DOF. CLOiSim builds revolute joints as 1-DOF spherical joints, so the drive can be on any axis.
	private sealed class Joint
	{
		public ArticulationBody body;
		public string name;
		public ArticulationDriveAxis axis;
		public bool angular;    // drive values in degrees, joint positions in radians
		public float position0; // rad (or m)
		public ArticulationDrive drive0;

		public ArticulationDrive Drive
		{
			get => axis switch { ArticulationDriveAxis.Y => body.yDrive, ArticulationDriveAxis.Z => body.zDrive, _ => body.xDrive };
			set
			{
				switch (axis)
				{
				case ArticulationDriveAxis.Y: body.yDrive = value; break;
				case ArticulationDriveAxis.Z: body.zDrive = value; break;
				default: body.xDrive = value; break;
				}
			}
		}

		// Drive value (target or limit) in joint units (rad or m).
		public float ToJointUnits(float driveValue) => angular ? driveValue * Mathf.Deg2Rad : driveValue;
		public float ToDriveUnits(float jointValue) => angular ? jointValue * Mathf.Rad2Deg : jointValue;
	}

	// Same rules as Helper.MimicJoint / Articulation: the axis of the only unlocked DOF. False for multi-DOF joints.
	private static bool TryGetDriveAxis(ArticulationBody body, out ArticulationDriveAxis axis, out bool angular)
	{
		axis = ArticulationDriveAxis.X;
		angular = true;
		static bool Free(ArticulationDofLock l) => l != ArticulationDofLock.LockedMotion;
		switch (body.jointType)
		{
		case ArticulationJointType.RevoluteJoint:
			return true;
		case ArticulationJointType.PrismaticJoint:
			angular = false;
			if (Free(body.linearLockX)) { axis = ArticulationDriveAxis.X; return true; }
			if (Free(body.linearLockY)) { axis = ArticulationDriveAxis.Y; return true; }
			if (Free(body.linearLockZ)) { axis = ArticulationDriveAxis.Z; return true; }
			return false;
		case ArticulationJointType.SphericalJoint:
			var x = Free(body.twistLock);
			var y = Free(body.swingYLock);
			var z = Free(body.swingZLock);
			if (x && !y && !z) { axis = ArticulationDriveAxis.X; return true; }
			if (!x && y && !z) { axis = ArticulationDriveAxis.Y; return true; }
			if (!x && !y && z) { axis = ArticulationDriveAxis.Z; return true; }
			return false;
		default:
			return false;
		}
	}

	private sealed class Robot
	{
		public string name;
		public ArticulationBody root;
		public Vector3 rootPosition0;
		public Quaternion rootRotation0;
		public ArticulationBody pelvis;
		public readonly List<Joint> joints = new List<Joint>();
		public readonly List<Collider> colliders = new List<Collider>();
		public readonly List<Collider> footColliders = new List<Collider>();
		public readonly List<Transform> feet = new List<Transform>();
		// Stance of the current scenario: ankle pitch offset (rad) and the root rotation that keeps the soles flat.
		public float stancePitch;
		public Quaternion stanceRotation;
		public (float pitch, Quaternion rotation)? centeredStance;
		// Per stance (keyed by its pitch).
		public readonly Dictionary<float, StanceGeometry> stanceShapes = new Dictionary<float, StanceGeometry>();
		// Islands split off by the SDF import (hands): they follow a link of this robot (KinematicIslandFollower).
		public readonly List<SDFormat.Helper.KinematicIslandFollower> followers = new List<SDFormat.Helper.KinematicIslandFollower>();
		public float pelvisHeight0; // pelvis height and up right after the last reset
		public Vector3 pelvisUp0;
	}

	private sealed class StanceGeometry
	{
		public float rootAboveLowest;   // root height above the lowest collider
		public float pelvisAboveRoot;
		public Vector3 pelvisUp;
		public readonly List<(ArticulationBody body, Vector3 position, Quaternion rotation)> islands =
			new List<(ArticulationBody, Vector3, Quaternion)>(); // island roots relative to the robot root
	}

	private sealed class RunConfig
	{
		public string scenario;
		public float dt;
		public int positionIterations;
		public int velocityIterations;
		public float gain = 1f;
	}

	private sealed class Row
	{
		public readonly Dictionary<string, string> values = new Dictionary<string, string>();
		public void Set(string key, float value) => values[key] = float.IsNaN(value) ? "nan" : value.ToString("G6", CultureInfo.InvariantCulture);
		public void Set(string key, bool value) => values[key] = value ? "1" : "0";
		public void Set(string key, string value) => values[key] = value;
	}

	private static readonly string[] Columns =
	{
		"backend", "tag", "scenario", "robots", "dt", "pos_iter", "vel_iter", "gain", "sim_s", "steps",
		"step_ms_mean", "step_ms_p95", "diverged", "fell", "pelvis_drift_m", "joint_err_rms_rad", "joint_err_max_rad",
		"foot_slip_m", "peak_accel_mps2", "max_penetration_m", "overshoot_pct", "settle_s", "steady_err_rad", "track_rms_rad",
		"max_tilt_deg", "fall_time_s", "stance_pitch_rad",
		// solver residual per step (PhysX 5 only): scene = every constraint, art = the robots' articulation joints
		"res_scene_pos_rms", "res_scene_pos_max", "res_scene_vel_rms", "res_scene_vel_max", "res_art_pos_rms", "res_art_pos_max",
		"forward_m", "lateral_m", "yaw_deg", "wheel_mismatch_m", "brake_path_m", "end_speed_mps", "brake_speed_mps",
	};

	private string _outputDir;
	private readonly List<Robot> _robots = new List<Robot>();
	private readonly List<Row> _rows = new List<Row>();
	private readonly List<double> _stepMs = new List<double>();
	private readonly ResidualStats _sceneResidual = new ResidualStats();
	private readonly ResidualStats _articulationResidual = new ResidualStats();

	// Mean of the per-step rms and largest per-step max of one run.
	private sealed class ResidualStats
	{
		private double _positionRms;
		private double _velocityRms;
		private int _count;
		public float positionMax;
		public float velocityMax;

		public void Clear()
		{
			_positionRms = _velocityRms = 0;
			_count = 0;
			positionMax = velocityMax = 0f;
		}

		public void Add(in PhysX5Native.SolverResidual r)
		{
			_positionRms += r.positionRms;
			_velocityRms += r.velocityRms;
			_count++;
			positionMax = Mathf.Max(positionMax, r.positionMax);
			velocityMax = Mathf.Max(velocityMax, r.velocityMax);
		}

		public float PositionRms => _count > 0 ? (float)(_positionRms / _count) : float.NaN;
		public float VelocityRms => _count > 0 ? (float)(_velocityRms / _count) : float.NaN;
		public bool Any => _count > 0;
	}

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
	private static void Bootstrap()
	{
		var outputDir = Arg("-physicsBenchmark");
		if (string.IsNullOrEmpty(outputDir))
		{
			return;
		}
		// Runs after Awake and before Start, so Main still picks up the directory of the generated world.
		var worldDir = Arg("-benchWorldDir");
		if (!string.IsNullOrEmpty(worldDir))
		{
			var main = FindAnyObjectByType<Main>();
			if (main != null)
			{
				main.AddWorldRootDirectory(worldDir);
			}
			else
			{
				Debug.LogWarning(LogPrefix + "Main not found; -benchWorldDir is ignored");
			}
		}

		var go = new GameObject("PhysicsBenchmark");
		DontDestroyOnLoad(go);
		go.AddComponent<PhysicsBenchmark>()._outputDir = outputDir;
	}

	private IEnumerator Start()
	{
		Debug.Log(LogPrefix + "waiting for the world to load");
		var timeout = ReadFloat("-benchLoadTimeout", WorldLoadTimeoutSeconds);
		var waited = 0f;
		Main main = null;
		while (main == null || !main.IsWorldLoaded)
		{
			if (waited > timeout)
			{
				Debug.LogError(LogPrefix + "world did not load in " + timeout + " s");
				Quit(3);
				yield break;
			}
			main ??= FindAnyObjectByType<Main>();
			waited += Time.unscaledDeltaTime;
			yield return null;
		}
		// let plugins finish their start-up before stepping by hand
		for (var i = 0; i < 30; i++)
		{
			yield return null;
		}

		var prefix = Arg("-benchModel") ?? "CLOiD_B7";
		CollectRobots(prefix);
		if (_robots.Count == 0)
		{
			Debug.LogError(LogPrefix + "no articulated root model named '" + prefix + "*' found");
			Quit(4);
			yield break;
		}
		var first = _robots[0].root;
		Debug.Log(LogPrefix + _robots.Count + " robot(s), " + _robots[0].joints.Count + " joints each, backend "
			+ BackendName() + $", imported iterations {first.solverIterations}/{first.solverVelocityIterations}");

		var scenarios = (Arg("-benchScenarios") ?? "stand,drop,hang_step,gain_sweep").Split(',').Select(s => s.Trim()).ToArray();
		var dts = ParseFloats(Arg("-benchDts") ?? "0.01,0.005,0.002,0.001");
		var iterations = (Arg("-benchIterations") ?? "10x5,4x1,32x8").Split(',').Select(ParseIterations).ToArray();

		var previousMode = Physics.simulationMode;
		Physics.simulationMode = SimulationMode.Script;
		try
		{
			foreach (var scenario in scenarios)
			{
				foreach (var dt in dts)
				{
					foreach (var (positionIterations, velocityIterations) in iterations)
					{
						if (scenario == "gain_sweep")
						{
							foreach (var gain in GainFactors)
							{
								Execute(new RunConfig { scenario = scenario, dt = dt, positionIterations = positionIterations, velocityIterations = velocityIterations, gain = gain });
								yield return null;
							}
						}
						else
						{
							Execute(new RunConfig { scenario = scenario, dt = dt, positionIterations = positionIterations, velocityIterations = velocityIterations });
							yield return null;
						}
					}
				}
			}
		}
		finally
		{
			foreach (var robot in _robots)
			{
				robot.stancePitch = 0f;
				robot.stanceRotation = robot.rootRotation0;
				ResetRobot(robot, 0.002f, false);
			}
			Physics.simulationMode = previousMode;
		}

		var path = WriteCsv();
		Debug.Log(LogPrefix + "wrote " + _rows.Count + " rows to " + path);
		Quit(0);
	}

	// ---- robots ----

	public static List<IslandFollower> CollectIslandFollowers(Transform root)
	{
		var pending = FindObjectsByType<IslandFollower>()
			.Where(f => f.ParentLink != null).OrderBy(f => f.ParentLink.name, StringComparer.Ordinal).ToList();
		var followers = new List<IslandFollower>();
		// Detached children are no longer descendants of the robot. Visit their mounts parent-first.
		for (var i = -1; i < followers.Count && pending.Count > 0; ++i)
		{
			var parent = i < 0 ? root : followers[i].transform;
			foreach (var follower in pending)
			{
				if (follower.ParentLink.IsChildOf(parent))
					followers.Add(follower);
			}
			pending.RemoveAll(f => f.ParentLink.IsChildOf(parent));
		}
		return followers;
	}

	private void CollectRobots(string prefix)
	{
		foreach (var model in FindObjectsByType<SDFormat.Helper.Model>().OrderBy(m => m.name, StringComparer.Ordinal))
		{
			if (!model.name.StartsWith(prefix, StringComparison.Ordinal))
			{
				continue;
			}
			var root = model.GetComponentsInChildren<ArticulationBody>().FirstOrDefault(b => b.isRoot);
			if (root == null || _robots.Any(r => r.root == root))
			{
				continue;
			}

			var robot = new Robot
			{
				name = model.name,
				root = root,
				rootPosition0 = ModelPosition(model, root),
				rootRotation0 = ModelRotation(model, root),
			};

			foreach (var body in root.GetComponentsInChildren<ArticulationBody>())
			{
				if (body.isRoot || body.dofCount != 1 || !TryGetDriveAxis(body, out var axis, out var angular))
				{
					continue;
				}
				var link = body.GetComponent<SDFormat.Helper.Link>();
				var joint = new Joint
				{
					body = body,
					name = link != null && !string.IsNullOrEmpty(link.JointName) ? link.JointName : body.name,
					axis = axis,
					angular = angular,
				};
				joint.drive0 = joint.Drive;
				joint.position0 = joint.ToJointUnits(joint.drive0.target); // the commanded pose, not the settled one
				robot.joints.Add(joint);
			}

			robot.pelvis = root.GetComponentsInChildren<ArticulationBody>().FirstOrDefault(b => b.name == "pelvis") ?? root;
			foreach (var collider in root.GetComponentsInChildren<Collider>())
			{
				if (collider.isTrigger || !collider.enabled)
				{
					continue;
				}
				robot.colliders.Add(collider);
				var owner = collider.GetComponentInParent<ArticulationBody>();
				if (owner != null && owner.name.Contains("ankle_roll"))
				{
					var footCollider = collider;
					if (HasArg("-benchBoxFeet") && collider is MeshCollider mesh && mesh.sharedMesh != null)
					{
						var bounds = mesh.sharedMesh.bounds;
						var box = mesh.gameObject.AddComponent<BoxCollider>();
						box.center = bounds.center;
						box.size = bounds.size;
						box.sharedMaterial = mesh.sharedMaterial;
						box.contactOffset = mesh.contactOffset;
						mesh.enabled = false;
						robot.colliders.Remove(collider);
						robot.colliders.Add(box);
						footCollider = box;
						Debug.Log(LogPrefix + "foot " + owner.name + ": mesh collider replaced by box " + bounds.size);
					}
					robot.footColliders.Add(footCollider);
					if (!robot.feet.Contains(owner.transform))
					{
						robot.feet.Add(owner.transform);
					}
				}
			}
			robot.stanceRotation = robot.rootRotation0;
			robot.followers.AddRange(CollectIslandFollowers(root.transform));
			if (HasArg("-benchNoIslandCollision"))
			{
				foreach (var collider in robot.followers.SelectMany(f => f.GetComponentsInChildren<Collider>()))
				{
					collider.enabled = false;
				}
				Debug.Log(LogPrefix + robot.name + ": colliders of " + robot.followers.Count + " split-off island(s) disabled");
			}
			var tilt = Quaternion.Angle(robot.rootRotation0, root.transform.rotation);
			Debug.Log(LogPrefix + robot.name + ": reference pose " + robot.rootPosition0.ToString("F4") + " " + robot.rootRotation0.eulerAngles
				+ " (loaded pose " + root.transform.position.ToString("F4") + ", " + tilt.ToString("F2", CultureInfo.InvariantCulture) + " deg off)");
			_robots.Add(robot);
		}
	}

	// Position of the model as the SDF places it (the height does not matter: every reset lifts the robot onto the floor).
	private static Vector3 ModelPosition(SDFormat.Helper.Model model, ArticulationBody root)
	{
		if (root.transform == model.transform && model.GetPoseCount() > 0)
		{
			var parent = model.transform.parent;
			var local = model.GetPose().position;
			return parent != null ? parent.TransformPoint(local) : local;
		}
		return root.transform.position;
	}

	// Rotation of the model as the SDF places it; loading may have tipped the robot over before the benchmark starts.
	private static Quaternion ModelRotation(SDFormat.Helper.Model model, ArticulationBody root)
	{
		if (root.transform == model.transform && model.GetPoseCount() > 0)
		{
			var parent = model.transform.parent;
			var local = model.GetPose().rotation;
			return parent != null ? parent.rotation * local : local;
		}
		return Quaternion.Euler(0f, root.transform.rotation.eulerAngles.y, 0f);
	}

	private static bool IsAnklePitch(Joint joint) => joint.name.Contains("ankle_pitch");

	// Drives and joint state of the reset pose: the model's targets plus the stance offset on the ankle pitch joints.
	private static void RestoreJoints(Robot robot, float extraPitch = 0f)
	{
		foreach (var joint in robot.joints)
		{
			var drive = joint.drive0;
			var position = joint.position0;
			if (IsAnklePitch(joint))
			{
				position += robot.stancePitch + extraPitch;
				drive.target = joint.ToDriveUnits(position);
			}
			joint.Drive = drive;
			joint.body.jointPosition = new ArticulationReducedSpace(position);
			joint.body.jointVelocity = new ArticulationReducedSpace(0f);
			joint.body.jointForce = new ArticulationReducedSpace(0f);
		}
	}

	// Every run starts here: each robot is put high in the air (no contacts) for QuiesceSeconds so nothing
	// of the previous run (contact pairs, warm-start impulses, sleep state) is left, then it is put back.
	private void ResetAll(float clearance, bool immovable, float dt)
	{
		foreach (var robot in _robots)
		{
			StanceShape(robot);
		}
		foreach (var robot in _robots)
		{
			// the run's own immovable setting: toggling it rebuilds the articulation on some backends
			robot.root.immovable = immovable;
			robot.root.TeleportRoot(robot.rootPosition0 + Vector3.up * QuiesceLift, robot.stanceRotation);
			RestoreJoints(robot);
		}
		var steps = Mathf.Max(5, Mathf.RoundToInt(QuiesceSeconds / dt));
		for (var i = 0; i < steps; i++)
		{
			Physics.Simulate(dt);
		}
		foreach (var robot in _robots)
		{
			ResetRobot(robot, clearance, immovable);
		}
	}

	// Geometry of the current stance, measured once with a zero-length step (which leaves small, history dependent
	// velocities and pose errors behind; the quiet phase and the reset that follow overwrite them).
	private static StanceGeometry StanceShape(Robot robot)
	{
		if (robot.stanceShapes.TryGetValue(robot.stancePitch, out var shape))
		{
			return shape;
		}
		robot.root.TeleportRoot(robot.rootPosition0, robot.stanceRotation);
		RestoreJoints(robot);
		Physics.Simulate(1e-6f);
		Physics.SyncTransforms();
		var rootPose = robot.root.transform;
		var rootY = rootPose.position.y;
		var lowest = robot.colliders.Count > 0 ? robot.colliders.Min(c => c.bounds.min.y) : rootY;
		shape = new StanceGeometry
		{
			rootAboveLowest = rootY - lowest,
			pelvisAboveRoot = robot.pelvis.transform.position.y - rootY,
			pelvisUp = robot.pelvis.transform.up,
		};
		var inverse = Quaternion.Inverse(rootPose.rotation);
		foreach (var follower in robot.followers)
		{
			follower.Follow();
			var island = follower.GetComponent<ArticulationBody>();
			shape.islands.Add((island, inverse * (island.transform.position - rootPose.position),
				inverse * island.transform.rotation));
		}
		robot.stanceShapes[robot.stancePitch] = shape;
		return shape;
	}

	// Puts the robot back into its reset joint state and drives, with its lowest collider `clearance` above y = 0.
	// Only writes state (no step): every backend then starts the run from exactly the same values.
	private static void ResetRobot(Robot robot, float clearance, bool immovable)
	{
		var shape = StanceShape(robot);
		var rootY = clearance + shape.rootAboveLowest;
		robot.root.immovable = immovable;
		var rootPosition = new Vector3(robot.rootPosition0.x, rootY, robot.rootPosition0.z);
		robot.root.TeleportRoot(rootPosition, robot.stanceRotation);
		RestoreJoints(robot);
		foreach (var (island, position, rotation) in shape.islands)
		{
			island.TeleportRoot(rootPosition + robot.stanceRotation * position, robot.stanceRotation * rotation);
			if (!island.immovable)
			{
				island.linearVelocity = Vector3.zero;
				island.angularVelocity = Vector3.zero;
			}
			island.WakeUp();
		}
		if (!robot.root.immovable)
		{
			robot.root.linearVelocity = Vector3.zero;
			robot.root.angularVelocity = Vector3.zero;
		}
		if (HasArg("-benchNoSleep"))
		{
			robot.root.sleepThreshold = 0f;
		}
		robot.root.WakeUp();
		robot.pelvisHeight0 = rootY + shape.pelvisAboveRoot;
		robot.pelvisUp0 = shape.pelvisUp;
	}

	// stand_centered: the ankle pitch offset that puts the centre of mass over the middle of the soles, and the root
	// rotation that keeps the soles flat with it. Found once per robot by a scan with the robot fixed in the air.
	private static (float pitch, Quaternion rotation) CenteredStance(Robot robot)
	{
		if (robot.centeredStance.HasValue)
		{
			return robot.centeredStance.Value;
		}
		var result = (0f, robot.rootRotation0);
		if (robot.footColliders.Count > 0 && robot.joints.Any(IsAnklePitch))
		{
			robot.root.immovable = true;
			var bestErr = float.MaxValue;
			for (var pitch = -0.3f; pitch <= 0.3001f; pitch += 0.005f)
			{
				robot.root.TeleportRoot(robot.rootPosition0 + Vector3.up * QuiesceLift, robot.rootRotation0);
				RestoreJoints(robot, pitch - robot.stancePitch);
				Physics.Simulate(1e-6f);
				Physics.SyncTransforms();
				var (err, normal) = ComOffsetAlongSoles(robot);
				if (Mathf.Abs(err) < bestErr)
				{
					bestErr = Mathf.Abs(err);
					result = (pitch, Quaternion.FromToRotation(normal, Vector3.up) * robot.rootRotation0);
				}
			}
			Debug.Log(LogPrefix + robot.name + ": centred stance ankle pitch " + result.Item1.ToString("F3", CultureInfo.InvariantCulture)
				+ " rad, residual CoM offset " + (bestErr * 1000f).ToString("F1", CultureInfo.InvariantCulture) + " mm");
		}
		robot.centeredStance = result;
		return result;
	}

	// Mean distance (m) of the centre of mass from the sole centres along the sole length, and the mean sole normal.
	private static (float offset, Vector3 normal) ComOffsetAlongSoles(Robot robot)
	{
		var bodies = robot.root.GetComponentsInChildren<ArticulationBody>();
		var mass = bodies.Sum(b => b.mass);
		var com = bodies.Aggregate(Vector3.zero, (acc, b) => acc + b.mass * b.worldCenterOfMass) / mass;
		var offset = 0f;
		var normal = Vector3.zero;
		foreach (var collider in robot.footColliders)
		{
			var local = collider switch
			{
				MeshCollider m when m.sharedMesh != null => m.sharedMesh.bounds,
				BoxCollider b => new Bounds(b.center, b.size),
				_ => new Bounds(Vector3.zero, Vector3.one),
			};
			var size = local.size;
			var lengthAxis = size.x >= size.y && size.x >= size.z ? Vector3.right : size.y >= size.z ? Vector3.up : Vector3.forward;
			var normalAxis = size.x <= size.y && size.x <= size.z ? Vector3.right : size.y <= size.z ? Vector3.up : Vector3.forward;
			var t = collider.transform;
			offset += Vector3.Dot(com - t.TransformPoint(local.center), t.TransformDirection(lengthAxis).normalized);
			var n = t.TransformDirection(normalAxis).normalized;
			normal += Vector3.Dot(n, Vector3.up) >= 0f ? n : -n;
		}
		return (offset / robot.footColliders.Count, normal.normalized);
	}

	private static void SetIterations(Robot robot, int positionIterations, int velocityIterations)
	{
		robot.root.solverIterations = positionIterations;
		robot.root.solverVelocityIterations = velocityIterations;
	}

	private static float JointTargetRad(Joint joint)
	{
		return joint.ToJointUnits(joint.Drive.target);
	}

	private static void SetJointTargetRad(Joint joint, float value)
	{
		var drive = joint.Drive;
		drive.target = joint.ToDriveUnits(value);
		joint.Drive = drive;
	}

	// ---- stepping ----

	private void StepOnce(float dt)
	{
		var watch = Stopwatch.StartNew();
		Physics.Simulate(dt);
		watch.Stop();
		_stepMs.Add(watch.Elapsed.TotalMilliseconds);
		if (_robots.Count > 0 && PhysX5Native.GetSceneSolverResidual(_robots[0].root, out var scene) == PhysX5Native.Result.Ok)
		{
			_sceneResidual.Add(scene);
		}
		foreach (var robot in _robots)
		{
			if (PhysX5Native.GetArticulationSolverResidual(robot.root, out var articulation) == PhysX5Native.Result.Ok)
			{
				_articulationResidual.Add(articulation);
			}
		}
		// FixedUpdate does not run in SimulationMode.Script: the split-off islands follow their links here instead
		// (after the step, when the parent link transforms are current).
		foreach (var robot in _robots)
		{
			foreach (var follower in robot.followers)
			{
				follower.Follow();
			}
		}
	}

	private void Execute(RunConfig config)
	{
		_stepMs.Clear();
		_sceneResidual.Clear();
		_articulationResidual.Clear();
		var row = new Row();
		row.Set("backend", BackendName());
		row.Set("tag", Arg("-benchTag") ?? string.Empty);
		row.Set("scenario", config.scenario);
		row.Set("robots", _robots.Count.ToString(CultureInfo.InvariantCulture));
		row.Set("dt", config.dt);
		row.Set("pos_iter", config.positionIterations.ToString(CultureInfo.InvariantCulture));
		row.Set("vel_iter", config.velocityIterations.ToString(CultureInfo.InvariantCulture));
		row.Set("gain", config.gain);

		// A run steps for seconds inside one frame; FreezeWatchdog would take that for a hang and stop play mode.
		FreezeWatchdog.Suppress();
		try
		{
			foreach (var robot in _robots)
			{
				(robot.stancePitch, robot.stanceRotation) = config.scenario == "stand_centered" ? CenteredStance(robot) : (0f, robot.rootRotation0);
			}
			row.Set("stance_pitch_rad", _robots[0].stancePitch);
			switch (config.scenario)
			{
			case "straight":
			case "turn":
				RunDrive(config, row);
				break;
			case "stand":
			case "stand_centered":
				RunStand(config, row, ReadFloat("-benchStandSeconds", 10f));
				break;
			case "drop":
				RunDrop(config, row);
				break;
			case "hang_step":
			case "gain_sweep":
				RunHangStep(config, row);
				break;
			default:
				Debug.LogWarning(LogPrefix + "unknown scenario '" + config.scenario + "'");
				return;
			}
		}
		catch (Exception e)
		{
			Debug.LogError(LogPrefix + config.scenario + " failed: " + e);
			row.Set("diverged", true);
		}
		finally
		{
			FreezeWatchdog.Ping();
			FreezeWatchdog.Restore();
		}

		row.Set("steps", _stepMs.Count.ToString(CultureInfo.InvariantCulture));
		row.Set("sim_s", _stepMs.Count * config.dt);
		if (_stepMs.Count > 0)
		{
			var sorted = _stepMs.OrderBy(v => v).ToList();
			row.Set("step_ms_mean", (float)_stepMs.Average());
			row.Set("step_ms_p95", (float)sorted[Math.Min(sorted.Count - 1, (int)(0.95 * sorted.Count))]);
		}
		if (_sceneResidual.Any)
		{
			row.Set("res_scene_pos_rms", _sceneResidual.PositionRms);
			row.Set("res_scene_pos_max", _sceneResidual.positionMax);
			row.Set("res_scene_vel_rms", _sceneResidual.VelocityRms);
			row.Set("res_scene_vel_max", _sceneResidual.velocityMax);
		}
		if (_articulationResidual.Any)
		{
			row.Set("res_art_pos_rms", _articulationResidual.PositionRms);
			row.Set("res_art_pos_max", _articulationResidual.positionMax);
		}
		_rows.Add(row);
		Debug.Log(LogPrefix + string.Join(",", Columns.Select(c => c + "=" + (row.values.TryGetValue(c, out var v) ? v : ""))));
	}

	private int _dumpRun;

	// -benchDumpState: every articulation body's state in round-trip precision, to find where runs diverge.
	private void DumpState(string stage)
	{
		if (!HasArg("-benchDumpState"))
		{
			return;
		}
		if (stage == "reset")
		{
			_dumpRun++;
		}
		static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
		static string V(Vector3 v) => F(v.x) + " " + F(v.y) + " " + F(v.z);
		var sb = new StringBuilder();
		foreach (var robot in _robots)
		{
			foreach (var b in robot.root.GetComponentsInChildren<ArticulationBody>())
			{
				var q = b.transform.rotation;
				sb.Append("[STATE] run").Append(_dumpRun).Append(' ').Append(stage).Append(' ').Append(b.name)
					.Append(" p ").Append(V(b.transform.position)).Append(" q ").Append(F(q.x)).Append(' ').Append(F(q.y)).Append(' ').Append(F(q.z)).Append(' ').Append(F(q.w))
					.Append(" v ").Append(V(b.linearVelocity)).Append(" w ").Append(V(b.angularVelocity));
				if (!b.isRoot && b.dofCount == 1)
				{
					sb.Append(" jp ").Append(F(b.jointPosition[0])).Append(" jv ").Append(F(b.jointVelocity[0]));
				}
				sb.Append('\n');
			}
		}
		foreach (var b in FindObjectsByType<ArticulationBody>().Where(b => b.isRoot && _robots.All(r => r.root != b)).OrderBy(b => b.name, StringComparer.Ordinal))
		{
			sb.Append("[STATE] run").Append(_dumpRun).Append(' ').Append(stage).Append(" island:").Append(b.name)
				.Append(" p ").Append(V(b.transform.position)).Append(" immovable ").Append(b.immovable).Append(" sleeping ").Append(b.IsSleeping()).Append('\n');
		}
		File.AppendAllText(Path.Combine(_outputDir, "state_dump.txt"), sb.ToString());
	}

	private static bool IsBad(float v) => float.IsNaN(v) || float.IsInfinity(v);

	private void RunDrive(RunConfig config, Row row)
	{
		if (_robots.Count != 1 || !Mathf.Approximately(config.dt, Time.fixedDeltaTime))
			throw new InvalidOperationException("Drive tests require one robot and the Unity fixed timestep.");

		var robot = _robots[0];
		var micom = robot.root.GetComponentInChildren<MicomPlugin>();
		if (micom == null || micom.BenchmarkDrive == null)
			throw new InvalidOperationException("Drive tests require a Micom differential drive.");

		var drive = micom.BenchmarkDrive;
		var wheels = robot.joints.Select(j => j.body).Where(b => Motor.FindByArticulationBody(b) != null).ToArray();
		var radius = SDFormat.Extensions.GetValue<float>(micom.GetPluginParameters(), "wheel/radius");
		if (wheels.Length != 2 || !(radius > 0f))
			throw new InvalidOperationException("Expected two driven wheels with a positive radius.");
		var centers = new Vector3[wheels.Length];
		var angles = new float[wheels.Length];
		var odom = new messages.Micom.Odometry
		{
			AngularVelocity = new messages.Micom.Odometry.Wheel(),
			LinearVelocity = new messages.Micom.Odometry.Wheel(),
			Pose = new messages.Vector3d(),
			Twist = new messages.Twist { Linear = new messages.Vector3d(), Angular = new messages.Vector3d() }
		};
		SetIterations(robot, config.positionIterations, config.velocityIterations);
		foreach (var follower in robot.followers)
		{
			var island = follower.GetComponent<ArticulationBody>();
			island.solverIterations = config.positionIterations;
			island.solverVelocityIterations = config.velocityIterations;
		}
		ResetAll(0.002f, false, config.dt);
		drive.Reset();
		var pose = robot.root.transform;
		var second = Mathf.RoundToInt(1f / config.dt);
		var turn = config.scenario == "turn";
		var origin = Vector3.zero;
		var heading = Vector3.forward;
		var brakePath = 0f;
		var mismatch = 0f;
		var endSpeed = 0f;
		for (var i = 0; i < 8 * second; i++)
		{
			var moving = i >= 2 * second && i < 6 * second;
			drive.Drive(moving && !turn ? 0.25f : 0f, moving && turn ? 0.5f : 0f);
			if (!drive.Update(odom, config.dt))
				throw new InvalidOperationException("Missing wheel odometry.");

			for (var w = 0; w < wheels.Length; w++)
			{
				centers[w] = wheels[w].transform.position;
				angles[w] = wheels[w].jointPosition[0] * Mathf.Rad2Deg;
			}
			if (i == 6 * second)
				row.Set("brake_speed_mps", endSpeed);
			var before = pose.position;
			var forward = Vector3.ProjectOnPlane(pose.forward, Vector3.up).normalized;
			if (i == 2 * second)
			{
				origin = before;
				heading = forward;
			}
			StepOnce(config.dt);
			var delta = Vector3.ProjectOnPlane(pose.position - before, Vector3.up);
			// Compare each wheel's arc with its own longitudinal travel, including braking.
			if (i >= 2 * second)
			{
				for (var w = 0; w < wheels.Length; w++)
				{
					var angle = Mathf.DeltaAngle(angles[w], wheels[w].jointPosition[0] * Mathf.Rad2Deg);
					var arc = Unity2SDF.Direction.Curve(angle) * Mathf.Deg2Rad * radius;
					var travel = Vector3.Dot(wheels[w].transform.position - centers[w], forward);
					mismatch += Mathf.Abs(arc - travel) / wheels.Length;
				}
			}
			endSpeed = delta.magnitude / config.dt;
			if (IsBad(endSpeed) || IsBad(mismatch))
				throw new InvalidOperationException("Invalid drive measurement.");
			if (i >= 6 * second)
				brakePath += delta.magnitude;
		}
		var displacement = pose.position - origin;
		row.Set("forward_m", Vector3.Dot(displacement, heading));
		row.Set("lateral_m", Vector3.Dot(displacement, Vector3.Cross(Vector3.up, heading)));
		row.Set("yaw_deg", Vector3.SignedAngle(heading, Vector3.ProjectOnPlane(pose.forward, Vector3.up), Vector3.up));
		row.Set("wheel_mismatch_m", mismatch);
		row.Set("brake_path_m", brakePath);
		row.Set("end_speed_mps", endSpeed);
		row.Set("diverged", false);
	}

	private void RunStand(RunConfig config, Row row, float seconds)
	{
		foreach (var robot in _robots)
		{
			SetIterations(robot, config.positionIterations, config.velocityIterations);
		}
		ResetAll(0.002f, false, config.dt);
		var steps = Mathf.RoundToInt(seconds / config.dt);
		var settleSteps = Mathf.RoundToInt(1f / config.dt);
		DumpState("reset");
		// link transforms are not written back until the first step: reference values come from the reset
		var heights0 = _robots.Select(r => r.pelvisHeight0).ToArray();
		var ups0 = _robots.Select(r => r.pelvisUp0).ToArray();
		var maxTilt = 0f;
		var fallTime = float.NaN;
		var startHeights = new float[_robots.Count];
		var startFeet = _robots.Select(r => new Vector3[r.feet.Count]).ToArray();
		double errSq = 0;
		long errCount = 0;
		var errMax = 0f;
		var fell = false;
		var diverged = false;

		for (var s = 0; s < steps && !diverged; s++)
		{
			StepOnce(config.dt);
			if (s == 0 || s == 9 || s == 99)
			{
				DumpState("step" + (s + 1));
			}
			for (var i = 0; i < _robots.Count; i++)
			{
				var robot = _robots[i];
				var height = robot.pelvis.transform.position.y;
				if (IsBad(height))
				{
					diverged = true;
					break;
				}
				var tilt = Vector3.Angle(robot.pelvis.transform.up, ups0[i]);
				maxTilt = Mathf.Max(maxTilt, tilt);
				var down = height < 0.6f * heights0[i] || tilt > FallTiltDeg;
				if (down && !fell)
				{
					fallTime = (s + 1) * config.dt;
				}
				fell |= down;
				if (s == settleSteps)
				{
					startHeights[i] = height;
					for (var f = 0; f < robot.feet.Count; f++)
					{
						startFeet[i][f] = robot.feet[f].position;
					}
				}
				if (s >= settleSteps)
				{
					foreach (var joint in robot.joints)
					{
						var err = Mathf.Abs(joint.body.jointPosition[0] - JointTargetRad(joint));
						if (IsBad(err))
						{
							diverged = true;
							continue;
						}
						errSq += err * err;
						errCount++;
						errMax = Mathf.Max(errMax, err);
					}
				}
			}
		}

		var drift = 0f;
		var slip = 0f;
		for (var i = 0; i < _robots.Count && !diverged; i++)
		{
			var robot = _robots[i];
			drift = Mathf.Max(drift, Mathf.Abs(robot.pelvis.transform.position.y - startHeights[i]));
			for (var f = 0; f < robot.feet.Count; f++)
			{
				var d = robot.feet[f].position - startFeet[i][f];
				slip = Mathf.Max(slip, new Vector2(d.x, d.z).magnitude);
			}
		}

		row.Set("diverged", diverged);
		row.Set("fell", fell);
		row.Set("pelvis_drift_m", diverged ? float.NaN : drift);
		row.Set("joint_err_rms_rad", errCount > 0 ? (float)Math.Sqrt(errSq / errCount) : float.NaN);
		row.Set("joint_err_max_rad", errCount > 0 ? errMax : float.NaN);
		row.Set("foot_slip_m", diverged ? float.NaN : slip);
		row.Set("max_tilt_deg", diverged ? float.NaN : maxTilt);
		row.Set("fall_time_s", fallTime);
	}

	private void RunDrop(RunConfig config, Row row)
	{
		foreach (var robot in _robots)
		{
			SetIterations(robot, config.positionIterations, config.velocityIterations);
		}
		ResetAll(0.05f, false, config.dt);
		var steps = Mathf.RoundToInt(2f / config.dt);
		var heights0 = _robots.Select(r => r.pelvisHeight0).ToArray();
		var lastVy = new float[_robots.Count];
		var peakAccel = 0f;
		var penetration = 0f;
		var fell = false;
		var diverged = false;

		for (var s = 0; s < steps && !diverged; s++)
		{
			StepOnce(config.dt);
			Physics.SyncTransforms();
			for (var i = 0; i < _robots.Count; i++)
			{
				var robot = _robots[i];
				var vy = robot.pelvis.linearVelocity.y;
				var height = robot.pelvis.transform.position.y;
				if (IsBad(vy) || IsBad(height))
				{
					diverged = true;
					break;
				}
				if (s > 0)
				{
					peakAccel = Mathf.Max(peakAccel, Mathf.Abs(vy - lastVy[i]) / config.dt);
				}
				lastVy[i] = vy;
				fell |= height < 0.6f * heights0[i];
				foreach (var collider in robot.footColliders)
				{
					penetration = Mathf.Max(penetration, -collider.bounds.min.y);
				}
			}
		}

		row.Set("diverged", diverged);
		row.Set("fell", fell);
		row.Set("peak_accel_mps2", diverged ? float.NaN : peakAccel);
		row.Set("max_penetration_m", diverged ? float.NaN : penetration);
	}

	// Fixed base in the air; every knee gets a step of StepSize after 0.5 s (towards the side with more range).
	// gain_sweep scales stiffness and damping of every drive by config.gain.
	private void RunHangStep(RunConfig config, Row row)
	{
		var knees = new List<(Joint joint, float target)>();
		foreach (var robot in _robots)
		{
			SetIterations(robot, config.positionIterations, config.velocityIterations);
		}
		ResetAll(0.3f, true, config.dt);
		foreach (var robot in _robots)
		{
			foreach (var joint in robot.joints)
			{
				if (!Mathf.Approximately(config.gain, 1f))
				{
					var drive = joint.drive0;
					drive.stiffness *= config.gain;
					drive.damping *= config.gain;
					joint.Drive = drive;
				}
				if (joint.name.Contains("knee"))
				{
					var target0 = JointTargetRad(joint);
					var drive = joint.Drive;
					var lower = joint.ToJointUnits(drive.lowerLimit);
					var upper = joint.ToJointUnits(drive.upperLimit);
					var direction = (upper - target0) >= (target0 - lower) ? 1f : -1f;
					knees.Add((joint, target0 + direction * StepSize));
				}
			}
		}

		var stepAt = Mathf.RoundToInt(0.5f / config.dt);
		var steps = Mathf.RoundToInt(2.5f / config.dt);
		var trackFrom = stepAt + Mathf.RoundToInt(0.5f / config.dt);
		var peakOvershoot = 0f;
		var settleStep = -1;
		double trackSq = 0;
		long trackCount = 0;
		var diverged = false;
		var lastErr = 0f;

		for (var s = 0; s < steps && !diverged; s++)
		{
			if (s == stepAt)
			{
				foreach (var (joint, target) in knees)
				{
					SetJointTargetRad(joint, target);
				}
			}
			StepOnce(config.dt);
			if (s < stepAt)
			{
				continue;
			}

			var withinBand = true;
			var worstErr = 0f;
			foreach (var (joint, target) in knees)
			{
				var position = joint.body.jointPosition[0];
				var velocity = joint.body.jointVelocity[0];
				var err = position - target;
				if (IsBad(position) || Mathf.Abs(err) > DivergedJointError + StepSize || Mathf.Abs(velocity) > DivergedJointVelocity)
				{
					diverged = true;
					break;
				}
				var start = JointStart(joint);
				var progress = (position - start) / (target - start); // 1 = on target
				peakOvershoot = Mathf.Max(peakOvershoot, (progress - 1f) * 100f);
				withinBand &= Mathf.Abs(err) <= 0.02f * StepSize;
				worstErr = Mathf.Max(worstErr, Mathf.Abs(err));
				if (s >= trackFrom)
				{
					trackSq += err * err;
					trackCount++;
				}
			}
			if (withinBand && settleStep < 0)
			{
				settleStep = s;
			}
			else if (!withinBand)
			{
				settleStep = -1;
			}
			lastErr = worstErr;
		}

		row.Set("diverged", diverged);
		row.Set("overshoot_pct", diverged ? float.NaN : peakOvershoot);
		row.Set("settle_s", diverged || settleStep < 0 ? float.NaN : (settleStep - stepAt) * config.dt);
		row.Set("steady_err_rad", diverged ? float.NaN : lastErr);
		row.Set("track_rms_rad", trackCount > 0 && !diverged ? (float)Math.Sqrt(trackSq / trackCount) : float.NaN);

		foreach (var robot in _robots)
		{
			foreach (var joint in robot.joints)
			{
				joint.Drive = joint.drive0;
			}
		}
	}

	private static float JointStart(Joint joint) => joint.ToJointUnits(joint.drive0.target);

	// ---- output ----

	private string WriteCsv()
	{
		Directory.CreateDirectory(_outputDir);
		var tag = Arg("-benchTag");
		var file = "physics_bench_" + Sanitize(BackendName()) + (string.IsNullOrEmpty(tag) ? "" : "_" + Sanitize(tag)) +
			"_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv";
		var path = Path.Combine(_outputDir, file);
		var sb = new StringBuilder();
		sb.AppendLine(string.Join(",", Columns));
		foreach (var row in _rows)
		{
			sb.AppendLine(string.Join(",", Columns.Select(c => row.values.TryGetValue(c, out var v) ? v.Replace(",", ";") : "")));
		}
		File.WriteAllText(path, sb.ToString());
		return path;
	}

	private static string Sanitize(string text) => new string(text.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());

	private static string BackendName()
	{
		var info = Physics.GetCurrentIntegrationInfo();
		return info.isFallback ? "fallback" : info.name;
	}

	// ---- arguments ----

	private static bool HasArg(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;

	private static string Arg(string name)
	{
		var args = Environment.GetCommandLineArgs();
		for (var i = 0; i < args.Length - 1; i++)
		{
			if (args[i] == name)
			{
				return args[i + 1];
			}
		}
		return null;
	}

	private static float ReadFloat(string name, float fallback)
	{
		var text = Arg(name);
		return text != null && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
	}

	private static float[] ParseFloats(string text)
	{
		return text.Split(',').Select(s => float.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToArray();
	}

	private static (int, int) ParseIterations(string text)
	{
		var parts = text.Trim().Split('x');
		return (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
	}

	private static void Quit(int code)
	{
#if UNITY_EDITOR
		UnityEditor.EditorApplication.Exit(code);
#else
		Application.Quit(code);
#endif
	}
}

#endif

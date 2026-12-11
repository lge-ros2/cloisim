/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace CLOiSim.Tests.EditMode
{
	/// <summary>
	/// EditMode tests for URTSensorManager.
	/// GPU-heavy paths (accel struct build, fence creation) are exercised via
	/// pure-logic reflection tests wherever the real GPU context is unavailable.
	/// Tests that do allocate GraphicsBuffers clean up after themselves.
	/// </summary>
	public class URTSensorManagerGrowScratchTests
	{
		private static readonly FieldInfo s_instanceField =
			typeof(URTSensorManager).GetField("s_instance",
				BindingFlags.NonPublic | BindingFlags.Static);

		private GameObject _managerGo;

		[SetUp]
		public void SetUp()
		{
			// Inject a lightweight Manager instance so DeferScratchFree can
			// enqueue rather than immediately disposing, matching runtime behaviour.
			_managerGo = new GameObject("URTMgrTest");
			var mgr = _managerGo.AddComponent<URTSensorManager>();
			s_instanceField.SetValue(null, mgr);
		}

		[TearDown]
		public void TearDown()
		{
			s_instanceField.SetValue(null, null);
			if (_managerGo != null)
				UnityEngine.Object.DestroyImmediate(_managerGo);
		}

		[Test]
		public void GrowScratch_ReturnsCurrentBufferWhenRequiredIsZero()
		{
			using var buf = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			var result = URTSensorManager.GrowScratch(buf, 0UL);
			Assert.That(result, Is.SameAs(buf));
		}

		[Test]
		public void GrowScratch_ReturnsCurrentBufferWhenCapacityAlreadySufficient()
		{
			// 8 ints × 4 bytes = 32 bytes capacity
			using var buf = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 8, 4);
			var result = URTSensorManager.GrowScratch(buf, 32UL);
			Assert.That(result, Is.SameAs(buf));
		}

		[Test]
		public void GrowScratch_ReturnsNullWhenBothCurrentAndRequiredAreNull()
		{
			var result = URTSensorManager.GrowScratch(null, 0UL);
			Assert.That(result, Is.Null);
		}

		[Test]
		public void GrowScratch_AllocatesNewBufferWithAtLeastTwoXHeadroomWhenInsufficient()
		{
			// 1 int = 4 bytes capacity — far below required 200
			var small = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 1, 4);
			const ulong required = 200UL;

			var grown = URTSensorManager.GrowScratch(small, required);
			try
			{
				Assert.That(grown, Is.Not.SameAs(small), "Must return a new, larger buffer");
				var grownBytes = (ulong)((long)grown.count * grown.stride);
				Assert.That(grownBytes, Is.GreaterThanOrEqualTo(required),
					"Grown buffer must satisfy the requirement");
				Assert.That(grownBytes, Is.GreaterThanOrEqualTo(required * 2),
					"Grown buffer must include 2x headroom");
			}
			finally
			{
				grown?.Dispose();
				// small was handed off to DeferScratchFree; the deferred queue on
				// the test instance holds it — DestroyImmediate in TearDown clears it.
			}
		}

		[Test]
		public void GrowScratch_NullCurrentBuffer_AllocatesNewBuffer()
		{
			const ulong required = 64UL;
			var grown = URTSensorManager.GrowScratch(null, required);
			try
			{
				Assert.That(grown, Is.Not.Null);
				var grownBytes = (ulong)((long)grown.count * grown.stride);
				Assert.That(grownBytes, Is.GreaterThanOrEqualTo(required));
			}
			finally
			{
				grown?.Dispose();
			}
		}
	}

	public class URTSensorManagerBackendSelectionTests
	{
		private static readonly MethodInfo s_selectBackend =
			typeof(URTSensorManager).GetMethod("SelectBackend",
				BindingFlags.NonPublic | BindingFlags.Static);

		private string _savedEnv;

		[SetUp]
		public void SaveEnv() =>
			_savedEnv = Environment.GetEnvironmentVariable("CLOISIM_URT_BACKEND");

		[TearDown]
		public void RestoreEnv() =>
			Environment.SetEnvironmentVariable("CLOISIM_URT_BACKEND", _savedEnv);

		[Test]
		public void SelectBackend_ComputeOverride_ReturnsComputeBackend()
		{
			Environment.SetEnvironmentVariable("CLOISIM_URT_BACKEND", "compute");
			var backend = s_selectBackend.Invoke(null, null);
			// RayTracingBackend.Compute == 1 by enum definition
			Assert.That((int)backend, Is.EqualTo(1));
		}

		[Test]
		public void SelectBackend_UnknownOverride_FallsBackToDefaultSelection()
		{
			Environment.SetEnvironmentVariable("CLOISIM_URT_BACKEND", "unknown_value");
			// Should not throw; returns Compute or Hardware depending on system.
			Assert.DoesNotThrow(() => s_selectBackend.Invoke(null, null));
		}

		[Test]
		public void SelectBackend_EmptyEnvVar_DoesNotThrow()
		{
			Environment.SetEnvironmentVariable("CLOISIM_URT_BACKEND", "");
			Assert.DoesNotThrow(() => s_selectBackend.Invoke(null, null));
		}
	}

	public class URTSensorManagerDoubleBufferStateTests
	{
		private static readonly FieldInfo s_instanceField =
			typeof(URTSensorManager).GetField("s_instance",
				BindingFlags.NonPublic | BindingFlags.Static);

		private static readonly FieldInfo s_activeIndexField =
			typeof(URTSensorManager).GetField("_activeIndex",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_dirtyArrField =
			typeof(URTSensorManager).GetField("_dirtyArr",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_hasTraceFenceField =
			typeof(URTSensorManager).GetField("_hasTraceFence",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_frameOfLastTraceField =
			typeof(URTSensorManager).GetField("_frameOfLastTrace",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly MethodInfo s_isPriorTraceConsumed =
			typeof(URTSensorManager).GetMethod("IsPriorTraceConsumed",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_diagHistoryField =
			typeof(URTSensorManager).GetField("_diagHistory",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly MethodInfo s_diagRecord =
			typeof(URTSensorManager).GetMethod("DiagRecord",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_diagRingSize =
			typeof(URTSensorManager).GetField("DiagRingSize",
				BindingFlags.NonPublic | BindingFlags.Static);

		private GameObject _managerGo;
		private URTSensorManager _mgr;

		[SetUp]
		public void SetUp()
		{
			_managerGo = new GameObject("URTMgrTest");
			_mgr = _managerGo.AddComponent<URTSensorManager>();
			s_instanceField.SetValue(null, _mgr);
		}

		[TearDown]
		public void TearDown()
		{
			s_instanceField.SetValue(null, null);
			if (_managerGo != null)
				UnityEngine.Object.DestroyImmediate(_managerGo);
		}

		[Test]
		public void InitialState_ActiveIndexIsZero()
		{
			Assert.That((int)s_activeIndexField.GetValue(_mgr), Is.EqualTo(0));
		}

		[Test]
		public void InitialState_BothStructsDirty()
		{
			var dirty = (bool[])s_dirtyArrField.GetValue(_mgr);
			Assert.That(dirty[0], Is.True, "Struct 0 must start dirty");
			Assert.That(dirty[1], Is.True, "Struct 1 must start dirty");
		}

		[Test]
		public void InitialState_NeitherStructHasTraceFence()
		{
			var hasTraceFence = (bool[])s_hasTraceFenceField.GetValue(_mgr);
			Assert.That(hasTraceFence[0], Is.False);
			Assert.That(hasTraceFence[1], Is.False);
		}

		[Test]
		public void InitialState_FrameOfLastTraceIsMinusOneForBothStructs()
		{
			var frames = (int[])s_frameOfLastTraceField.GetValue(_mgr);
			Assert.That(frames[0], Is.EqualTo(-1));
			Assert.That(frames[1], Is.EqualTo(-1));
		}

		[Test]
		public void MarkSceneDirty_SetsBothDirtyFlags()
		{
			// Clear dirty manually so we can verify MarkSceneDirty sets them
			var dirty = (bool[])s_dirtyArrField.GetValue(_mgr);
			dirty[0] = false;
			dirty[1] = false;

			URTSensorManager.MarkSceneDirty();

			dirty = (bool[])s_dirtyArrField.GetValue(_mgr);
			Assert.That(dirty[0], Is.True, "Struct 0 must be dirtied");
			Assert.That(dirty[1], Is.True, "Struct 1 must be dirtied");
		}

		[Test]
		public void IsPriorTraceConsumed_NeverTracedStruct_ReturnsTrue()
		{
			// _frameOfLastTrace[0] == -1 && _hasTraceFence[0] == false → consumed
			var result = (bool)s_isPriorTraceConsumed.Invoke(_mgr, new object[] { 0 });
			Assert.That(result, Is.True,
				"A struct that was never traced is trivially safe to mutate");
		}

		[Test]
		public void IsPriorTraceConsumed_BothStructsConsumedInitially()
		{
			Assert.That((bool)s_isPriorTraceConsumed.Invoke(_mgr, new object[] { 0 }), Is.True);
			Assert.That((bool)s_isPriorTraceConsumed.Invoke(_mgr, new object[] { 1 }), Is.True);
		}

		[Test]
		public void DiagRecord_RingBuffer_NeverExceedsDiagRingSize()
		{
			const int ringSize = 16; // Must match DiagRingSize constant
			const int insertions = 30;

			for (var i = 0; i < insertions; i++)
				s_diagRecord.Invoke(_mgr, new object[] { $"entry {i}" });

			var history = (Queue<string>)s_diagHistoryField.GetValue(_mgr);
			Assert.That(history.Count, Is.EqualTo(ringSize),
				"Ring buffer must cap at DiagRingSize regardless of insertion count");
		}

		[Test]
		public void DiagRecord_RingBuffer_RetainsLatestEntries()
		{
			for (var i = 0; i < 20; i++)
				s_diagRecord.Invoke(_mgr, new object[] { $"entry {i}" });

			var history = (Queue<string>)s_diagHistoryField.GetValue(_mgr);
			var entries = history.ToArray();

			// Last 16 of 20 entries should be entries 4-19
			Assert.That(entries[0], Is.EqualTo("entry 4"));
			Assert.That(entries[entries.Length - 1], Is.EqualTo("entry 19"));
		}

		[Test]
		public void AccelStructGeneration_StartsAtZero()
		{
			// Generation is per-instance; fresh component should start at 0
			var genField = typeof(URTSensorManager).GetField("_rtAccelStructGeneration",
				BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.That((int)genField.GetValue(_mgr), Is.EqualTo(0));
		}

		[Test]
		public void StructHasTlas_StartsAllFalse()
		{
			// Neither struct has been built; AccelStruct must not expose them.
			var structReadyField = typeof(URTSensorManager).GetField("_structReady",
				BindingFlags.NonPublic | BindingFlags.Instance);
			var flags = (bool[])structReadyField.GetValue(_mgr);
			Assert.That(flags[0], Is.False, "Struct 0 must not have a TLAS on init");
			Assert.That(flags[1], Is.False, "Struct 1 must not have a TLAS on init");
		}

		[Test]
		public void AccelStruct_ReturnsNullWhenNeitherStructHasTlas()
		{
			// Without a successful Build+swap, AccelStruct must return null so sensors
			// skip the dispatch rather than passing null UAV buffers to the GPU.
			Assert.That(URTSensorManager.AccelStruct, Is.Null,
				"AccelStruct must be null until a struct is built");
		}

		[Test]
		public void StructHasTlas_RemainsAllFalseAfterMarkSceneDirty()
		{
			// MarkSceneDirty triggers re-gather but does NOT set the TLAS flag;
			// the flag is only set after a successful Build+swap.
			URTSensorManager.MarkSceneDirty();

			var structReadyField = typeof(URTSensorManager).GetField("_structReady",
				BindingFlags.NonPublic | BindingFlags.Instance);
			var flags = (bool[])structReadyField.GetValue(_mgr);
			Assert.That(flags[0], Is.False);
			Assert.That(flags[1], Is.False);
		}
	}

	public class URTSensorManagerResetAndDeferredDisposeTests
	{
		private sealed class TrackingDisposable : IDisposable
		{
			public bool Disposed => DisposeCount > 0;
			public int DisposeCount { get; private set; }

			public void Dispose()
			{
				DisposeCount++;
			}
		}

		private static readonly FieldInfo s_instanceField =
			typeof(URTSensorManager).GetField("s_instance",
				BindingFlags.NonPublic | BindingFlags.Static);

		private static readonly FieldInfo s_rtContextField =
			typeof(URTSensorManager).GetField("_rtContext",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_rtAccelStructsField =
			typeof(URTSensorManager).GetField("_rtAccelStructs",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_rtBuildScratchBufferField =
			typeof(URTSensorManager).GetField("_rtBuildScratchBuffer",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_pendingPostTDRGenIncrementField =
			typeof(URTSensorManager).GetField("_pendingPostTDRGenIncrement",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_postResetResumeBuildFrameField =
			typeof(URTSensorManager).GetField("_postResetResumeBuildFrame",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_pendingFaultRecoveryField =
			typeof(URTSensorManager).GetField("_pendingFaultRecovery",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_deferredDisposeField =
			typeof(URTSensorManager).GetField("_deferredDispose",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_deferredScratchFreeField =
			typeof(URTSensorManager).GetField("_deferredScratchFree",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_registeredCamerasField =
			typeof(URTSensorManager).GetField("_registeredCameras",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly FieldInfo s_scratchSafetyFramesField =
			typeof(URTSensorManager).GetField("ScratchSafetyFrames",
				BindingFlags.NonPublic | BindingFlags.Static);

		private static readonly MethodInfo s_initializeMethod =
			typeof(URTSensorManager).GetMethod("Initialize",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly MethodInfo s_lateUpdateMethod =
			typeof(URTSensorManager).GetMethod("LateUpdate",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly MethodInfo s_resetSceneInternalMethod =
			typeof(URTSensorManager).GetMethod("ResetSceneInternal",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private GameObject _managerGo;
		private URTSensorManager _mgr;
		private List<(LogType type, string message)> _capturedLogs;
		private Application.LogCallback _logHandler;

		[SetUp]
		public void SetUp()
		{
			_capturedLogs = new List<(LogType, string)>();
			_logHandler = (condition, stackTrace, type) =>
			{
				if (condition != null && condition.Contains("[URTSensorManager]"))
					_capturedLogs.Add((type, condition));
			};
			Application.logMessageReceived += _logHandler;

			_managerGo = new GameObject("URTMgrResetTest");
			_mgr = _managerGo.AddComponent<URTSensorManager>();
			s_instanceField.SetValue(null, _mgr);
			s_initializeMethod.Invoke(_mgr, null);
		}

		[TearDown]
		public void TearDown()
		{
			if (_logHandler != null)
			{
				Application.logMessageReceived -= _logHandler;
				_logHandler = null;
			}

			s_instanceField.SetValue(null, null);
			if (_managerGo != null)
				UnityEngine.Object.DestroyImmediate(_managerGo);
		}

		private int DeferredDisposeCount =>
			((ICollection)s_deferredDisposeField.GetValue(_mgr)).Count;

		private int DeferredScratchCount =>
			((ICollection)s_deferredScratchFreeField.GetValue(_mgr)).Count;

		private void RequireInitializedContext()
		{
			if (s_rtContextField.GetValue(_mgr) == null)
				Assert.Ignore("RayTracingContext could not be initialized on this graphics device.");
		}

		[Test]
		public void ResetScene_WhenIdle_CompletesQuicklyWithoutGpuLostWarningAndDrainsDeferred()
		{
			RequireInitializedContext();

			var deferredTracker = new TrackingDisposable();
			URTSensorManager.DeferDispose(deferredTracker);

			var queuedScratch = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			URTSensorManager.DeferScratchFree(queuedScratch);

			var activeScratch = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			s_rtBuildScratchBufferField.SetValue(_mgr, activeScratch);

			var contextBefore = s_rtContextField.GetValue(_mgr);
			var structsBefore = (Array)s_rtAccelStructsField.GetValue(_mgr);
			var old0 = structsBefore.GetValue(0);
			var old1 = structsBefore.GetValue(1);
			var genBefore = URTSensorManager.AccelStructGeneration;
			_capturedLogs.Clear();

			var sw = Stopwatch.StartNew();
			URTSensorManager.ResetScene();
			sw.Stop();

			Assert.That(sw.ElapsedMilliseconds, Is.LessThan(200),
				"Idle ResetScene must not stall on a mid-frame GraphicsFence spin-wait");
			Assert.That(_capturedLogs.Exists(l => l.type == LogType.Warning &&
				(l.message.Contains("GPU may be lost") || l.message.Contains("timed out") || l.message.Contains("GPU timeout"))),
				Is.False, "Idle ResetScene must not log a false GPU-lost/timeout warning");

			Assert.That(deferredTracker.Disposed, Is.True,
				"Idle ResetScene should force-drain deferred disposals cleanly");
			Assert.That(queuedScratch.IsValid(), Is.False,
				"Idle ResetScene should force-drain deferred scratch buffers cleanly");
			Assert.That(activeScratch.IsValid(), Is.False,
				"Idle ResetScene should dispose the active build scratch buffer immediately");
			Assert.That(s_rtBuildScratchBufferField.GetValue(_mgr), Is.Null);
			Assert.That(DeferredDisposeCount, Is.EqualTo(0));
			Assert.That(DeferredScratchCount, Is.EqualTo(0));

			Assert.That(s_rtContextField.GetValue(_mgr), Is.SameAs(contextBefore),
				"Healthy RayTracingContext should be reused on normal reset");
			var structsAfter = (Array)s_rtAccelStructsField.GetValue(_mgr);
			Assert.That(structsAfter.GetValue(0), Is.Not.Null.And.Not.SameAs(old0));
			Assert.That(structsAfter.GetValue(1), Is.Not.Null.And.Not.SameAs(old1));

			Assert.That(URTSensorManager.AccelStructGeneration, Is.EqualTo(genBefore + 1));
			Assert.That((bool)s_pendingPostTDRGenIncrementField.GetValue(_mgr), Is.False);
			Assert.That((int)s_postResetResumeBuildFrameField.GetValue(_mgr), Is.EqualTo(Time.frameCount + 3));
		}

		[Test]
		public void ResetScene_WhenReadbackInFlight_DoesNotBlockOrMisdiagnoseTdrAndDefersDisposal()
		{
			RequireInitializedContext();

			var priorTracker = new TrackingDisposable();
			URTSensorManager.DeferDispose(priorTracker);

			var activeScratch = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			s_rtBuildScratchBufferField.SetValue(_mgr, activeScratch);

			var contextBefore = s_rtContextField.GetValue(_mgr);
			var structsBefore = (Array)s_rtAccelStructsField.GetValue(_mgr);
			var old0 = structsBefore.GetValue(0);
			var old1 = structsBefore.GetValue(1);
			var genBefore = URTSensorManager.AccelStructGeneration;
			_capturedLogs.Clear();

			Device.GpuReadbackBegin();
			try
			{
				var sw = Stopwatch.StartNew();
				URTSensorManager.ResetScene();
				sw.Stop();

				Assert.That(sw.ElapsedMilliseconds, Is.LessThan(200),
					"Normal ResetScene with in-flight readbacks must not block or spin-wait");
				Assert.That(_capturedLogs.Exists(l => l.type == LogType.Warning &&
					(l.message.Contains("GPU may be lost") || l.message.Contains("timed out") ||
					 l.message.Contains("GPU timeout") || l.message.Contains("fault recovery"))),
					Is.False, "In-flight readbacks during normal reset must not trigger false GPU-lost/TDR warnings");

				Assert.That(priorTracker.Disposed, Is.False,
					"Prior deferred disposals must not be force-freed while readbacks are in flight");
				Assert.That(activeScratch.IsValid(), Is.True,
					"Active build scratch buffer must be deferred rather than immediately disposed");
				Assert.That(s_rtBuildScratchBufferField.GetValue(_mgr), Is.Null);
				Assert.That(DeferredScratchCount, Is.EqualTo(1));
				// priorTracker + old accel structs [0] and [1]
				Assert.That(DeferredDisposeCount, Is.EqualTo(3));

				Assert.That(s_rtContextField.GetValue(_mgr), Is.SameAs(contextBefore),
					"Healthy RayTracingContext should not be torn down for an ordinary in-flight readback");
				var structsAfter = (Array)s_rtAccelStructsField.GetValue(_mgr);
				Assert.That(structsAfter.GetValue(0), Is.Not.Null.And.Not.SameAs(old0));
				Assert.That(structsAfter.GetValue(1), Is.Not.Null.And.Not.SameAs(old1));

				Assert.That(URTSensorManager.AccelStructGeneration, Is.EqualTo(genBefore + 1),
					"Normal reset must increment generation immediately rather than entering TDR deferred mode");
				Assert.That((bool)s_pendingPostTDRGenIncrementField.GetValue(_mgr), Is.False);
				Assert.That((int)s_postResetResumeBuildFrameField.GetValue(_mgr), Is.EqualTo(Time.frameCount + 3),
					"Normal reset with in-flight readbacks must keep the short 3-frame cooldown");
			}
			finally
			{
				Device.GpuReadbackEnd();
			}
		}

		[Test]
		public void FaultRecovery_ViaPendingFlagAndLateUpdate_DefersDisposalAndAppliesPostTdrCooldown()
		{
			RequireInitializedContext();

			var priorTracker = new TrackingDisposable();
			URTSensorManager.DeferDispose(priorTracker);

			var activeScratch = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			s_rtBuildScratchBufferField.SetValue(_mgr, activeScratch);

			var contextBefore = s_rtContextField.GetValue(_mgr);
			var structsBefore = (Array)s_rtAccelStructsField.GetValue(_mgr);
			var old0 = structsBefore.GetValue(0);
			var old1 = structsBefore.GetValue(1);
			var genBefore = URTSensorManager.AccelStructGeneration;
			_capturedLogs.Clear();

			s_pendingFaultRecoveryField.SetValue(_mgr, true);

			var sw = Stopwatch.StartNew();
			s_lateUpdateMethod.Invoke(_mgr, null);
			sw.Stop();

			Assert.That(sw.ElapsedMilliseconds, Is.LessThan(200),
				"Fault recovery must not spin-wait on a mid-frame fence");
			Assert.That((bool)s_pendingFaultRecoveryField.GetValue(_mgr), Is.False,
				"LateUpdate must consume _pendingFaultRecovery");
			Assert.That(_capturedLogs.Exists(l => l.type == LogType.Warning && l.message.Contains("fault")),
				Is.True, "Fault recovery should log a warning");

			Assert.That(priorTracker.Disposed, Is.False,
				"Fault recovery must defer disposal rather than force-disposing potentially faulted buffers");
			Assert.That(activeScratch.IsValid(), Is.True,
				"Fault recovery must defer the active scratch buffer");
			Assert.That(s_rtBuildScratchBufferField.GetValue(_mgr), Is.Null);
			Assert.That(DeferredScratchCount, Is.EqualTo(1));
			// priorTracker + old accel structs [0], [1] + old RayTracingContext
			Assert.That(DeferredDisposeCount, Is.EqualTo(4));

			Assert.That(s_rtContextField.GetValue(_mgr), Is.Not.Null.And.Not.SameAs(contextBefore),
				"Fault recovery must rebuild RayTracingContext from scratch");
			var structsAfter = (Array)s_rtAccelStructsField.GetValue(_mgr);
			Assert.That(structsAfter.GetValue(0), Is.Not.Null.And.Not.SameAs(old0));
			Assert.That(structsAfter.GetValue(1), Is.Not.Null.And.Not.SameAs(old1));

			Assert.That(URTSensorManager.AccelStructGeneration, Is.EqualTo(genBefore),
				"Fault recovery must defer the generation increment until cooldown expires");
			Assert.That((bool)s_pendingPostTDRGenIncrementField.GetValue(_mgr), Is.True);
			Assert.That((int)s_postResetResumeBuildFrameField.GetValue(_mgr), Is.EqualTo(Time.frameCount + 60),
				"Fault recovery must apply the extended 60-frame post-TDR cooldown");
		}

		[Test]
		public void FaultRecovery_DirectResetSceneInternal_DefersEvenWhenNoReadbacksInFlight()
		{
			RequireInitializedContext();
			Assert.That(Device.GpuReadbackInflight, Is.EqualTo(0));

			var priorTracker = new TrackingDisposable();
			URTSensorManager.DeferDispose(priorTracker);

			var genBefore = URTSensorManager.AccelStructGeneration;

			s_resetSceneInternalMethod.Invoke(_mgr, new object[] { true });

			Assert.That(priorTracker.Disposed, Is.False,
				"Fault recovery must stay on the deferred path even if GpuReadbackInflight is 0");
			Assert.That(URTSensorManager.AccelStructGeneration, Is.EqualTo(genBefore));
			Assert.That((bool)s_pendingPostTDRGenIncrementField.GetValue(_mgr), Is.True);
			Assert.That((int)s_postResetResumeBuildFrameField.GetValue(_mgr), Is.EqualTo(Time.frameCount + 60));
		}

		[Test]
		public void LateUpdate_DrainsDeferredDisposalsEvenAfterLastSensorUnregistered()
		{
			RequireInitializedContext();

			var camId = _managerGo.GetEntityId();
			Assert.That(URTSensorManager.Register(camId), Is.True);
			URTSensorManager.Unregister(camId);

			var registered = (HashSet<EntityId>)s_registeredCamerasField.GetValue(_mgr);
			Assert.That(registered.Count, Is.EqualTo(0), "All sensors should now be unregistered");
			Assert.That(_mgr.enabled, Is.True, "Manager component must remain active to drain deferred frees");

			var safetyFrames = (int)s_scratchSafetyFramesField.GetValue(null);
			var agedFrame = Time.frameCount - safetyFrames;

			var agedTracker = new TrackingDisposable();
			var disposeQueue = (Queue<(IDisposable resource, GraphicsFence fence, bool hasFence, int frame)>)
				s_deferredDisposeField.GetValue(_mgr);
			disposeQueue.Enqueue((agedTracker, default, false, agedFrame));

			var freshTracker = new TrackingDisposable();
			URTSensorManager.DeferDispose(freshTracker);

			var agedScratch = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 4, 4);
			var scratchQueue = (Queue<(GraphicsBuffer buffer, GraphicsFence fence, bool hasFence, int frame)>)
				s_deferredScratchFreeField.GetValue(_mgr);
			scratchQueue.Enqueue((agedScratch, default, false, agedFrame));

			s_lateUpdateMethod.Invoke(_mgr, null);

			Assert.That(agedTracker.Disposed, Is.True,
				"Aged deferred disposable must be drained in LateUpdate even with 0 registered sensors");
			Assert.That(agedScratch.IsValid(), Is.False,
				"Aged deferred scratch buffer must be drained in LateUpdate even with 0 registered sensors");
			Assert.That(freshTracker.Disposed, Is.False,
				"Fresh deferred disposable within safety frame window must stay queued");
			Assert.That(DeferredDisposeCount, Is.EqualTo(1));
			Assert.That(DeferredScratchCount, Is.EqualTo(0));
		}
	}

	public class DeviceDiagnosticsTests
	{
		private sealed class StubDevice : Device
		{
			protected override void OnAwake()
			{
				Mode = ModeType.NONE;
			}
		}

		private static readonly FieldInfo s_diagPublishCountField =
			typeof(Device).GetField("_diagPublishCount",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private static readonly MethodInfo s_reportPublishHzMethod =
			typeof(Device).GetMethod("ReportPublishHz",
				BindingFlags.NonPublic | BindingFlags.Instance);

		private GameObject _go;
		private StubDevice _device;
		private string _savedHzLogEnv;
		private List<(LogType type, string message)> _capturedLogs;
		private Application.LogCallback _logHandler;

		[SetUp]
		public void SetUp()
		{
			_savedHzLogEnv = Environment.GetEnvironmentVariable(CLOiSimEnv.DeviceHzLog);
			Environment.SetEnvironmentVariable(CLOiSimEnv.DeviceHzLog, null);

			_go = new GameObject("DiagDeviceTest");
			_device = _go.AddComponent<StubDevice>();
			_device.DeviceName = "TestSensor";
			_device.SetUpdateRate(10f);

			_capturedLogs = new List<(LogType, string)>();
			_logHandler = (condition, stackTrace, type) =>
			{
				if (condition != null && condition.Contains("[Device:TestSensor]"))
					_capturedLogs.Add((type, condition));
			};
			Application.logMessageReceived += _logHandler;
		}

		[TearDown]
		public void TearDown()
		{
			if (_logHandler != null)
			{
				Application.logMessageReceived -= _logHandler;
				_logHandler = null;
			}

			Environment.SetEnvironmentVariable(CLOiSimEnv.DeviceHzLog, _savedHzLogEnv);

			if (_go != null)
				UnityEngine.Object.DestroyImmediate(_go);
		}

		private void InvokeReportPublishHz(int publishCount, float elapsedSeconds)
		{
			s_diagPublishCountField.SetValue(_device, publishCount);
			s_reportPublishHzMethod.Invoke(_device, new object[] { elapsedSeconds });
		}

		[Test]
		public void ReportPublishHz_AtTargetRate_DoesNotLogWhenVerboseEnvUnset()
		{
			InvokeReportPublishHz(300, 30f);

			Assert.That(_device.PublishHz, Is.EqualTo(10f).Within(1e-3f));
			Assert.That(_capturedLogs, Is.Empty);
		}

		[Test]
		public void ReportPublishHz_UnderRate_WarnsOnceSuppressesRepeatsLogsRecoveryAndWarnsOnNextDrop()
		{
			// 1) Drop below 90% of target (5 Hz < 9 Hz): warn once.
			InvokeReportPublishHz(150, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(1));
			Assert.That(_capturedLogs[0].type, Is.EqualTo(LogType.Warning));
			Assert.That(_capturedLogs[0].message, Does.Contain("under rate"));

			// 2) Remain under rate: repeat warning suppressed.
			InvokeReportPublishHz(150, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(1),
				"Repeated under-rate intervals must suppress duplicate warnings");

			// 3) Recover to target rate (10 Hz >= 9 Hz): log recovery once.
			InvokeReportPublishHz(300, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(2));
			Assert.That(_capturedLogs[1].type, Is.EqualTo(LogType.Log));
			Assert.That(_capturedLogs[1].message, Does.Contain("(recovered)"));

			// 4) Remain at target rate: stay silent when verbose env is unset.
			InvokeReportPublishHz(300, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(2));

			// 5) Drop again (4 Hz < 9 Hz): warn again.
			InvokeReportPublishHz(120, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(3));
			Assert.That(_capturedLogs[2].type, Is.EqualTo(LogType.Warning));
			Assert.That(_capturedLogs[2].message, Does.Contain("under rate"));
		}

		[Test]
		public void ReportPublishHz_VerboseEnvViaCLOiSimEnv_LogsAllIntervalsAndReactsDynamically()
		{
			Environment.SetEnvironmentVariable(CLOiSimEnv.DeviceHzLog, "1");

			// Healthy interval logs info when CLOISIM_DEVICE_HZ_LOG=1.
			InvokeReportPublishHz(300, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(1));
			Assert.That(_capturedLogs[0].type, Is.EqualTo(LogType.Log));
			Assert.That(_capturedLogs[0].message, Does.Contain("publishHz="));
			Assert.That(_device.PublishHz, Is.EqualTo(10f).Within(1e-3f));

			// Under-rate transition warns.
			InvokeReportPublishHz(150, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(2));
			Assert.That(_capturedLogs[1].type, Is.EqualTo(LogType.Warning));

			// Continued under-rate logs info (not repeated warning) when verbose=1.
			InvokeReportPublishHz(150, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(3));
			Assert.That(_capturedLogs[2].type, Is.EqualTo(LogType.Log));
			Assert.That(_capturedLogs[2].message, Does.Not.Contain("under rate"));

			// Clearing the env var takes effect immediately without domain reload.
			Environment.SetEnvironmentVariable(CLOiSimEnv.DeviceHzLog, "0");

			InvokeReportPublishHz(300, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(4));
			Assert.That(_capturedLogs[3].type, Is.EqualTo(LogType.Log));
			Assert.That(_capturedLogs[3].message, Does.Contain("(recovered)"));

			InvokeReportPublishHz(300, 30f);
			Assert.That(_capturedLogs.Count, Is.EqualTo(4),
				"Healthy interval must be silent once CLOISIM_DEVICE_HZ_LOG is no longer 1");
		}
	}
}

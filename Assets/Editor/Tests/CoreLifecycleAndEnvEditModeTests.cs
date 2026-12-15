/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace CLOiSim.Tests.EditMode
{
	public class CLOiSimEnvTests
	{
		[Test]
		public void PhysXWorkerOverride_ZeroIsExplicitAndDisablingRestoresLaunchValue()
		{
			const string name = CLOiSimEnv.PhysXBackendThreads;
			var enabled = EditorTools.CLOiSimEnvironmentOverrides.IsOverridden(name);
			var previous = EditorTools.CLOiSimEnvironmentOverrides.GetOverrideValue(name);
			try
			{
				EditorTools.CLOiSimEnvironmentOverrides.SetOverride(name, true, "0");
				Assert.That(CLOiSimEnv.Get(name), Is.EqualTo("0"));
				EditorTools.CLOiSimEnvironmentOverrides.SetOverride(name, true, "2");
				Assert.That(CLOiSimEnv.Get(name), Is.EqualTo("2"));
				EditorTools.CLOiSimEnvironmentOverrides.SetOverride(name, false, "2");
				Assert.That(Environment.GetEnvironmentVariable(name),
					Is.EqualTo(EditorTools.CLOiSimEnvironmentOverrides.GetLaunchValue(name)));
			}
			finally
			{
				EditorTools.CLOiSimEnvironmentOverrides.SetOverride(name, enabled, previous);
			}
		}

		private const string TestEnvVar = "CLOISIM_EDITMODE_TEST_ENV_VAR";
		private readonly List<string> _touchedVars = new();

		private void SetEnv(string name, string value)
		{
			if (!_touchedVars.Contains(name))
			{
				_touchedVars.Add(name);
			}

			Environment.SetEnvironmentVariable(name, value);
		}

		[TearDown]
		public void TearDown()
		{
			foreach (var name in _touchedVars)
			{
				Environment.SetEnvironmentVariable(name, null);
			}
			_touchedVars.Clear();
		}

		[Test]
		public void SplitPathList_WindowsDrivePaths_PreservesColonsAndRemovesEmptyEntries()
		{
			var result = CLOiSimEnv.SplitPathList(@"C:\Unity\cloisim\models;D:\extra\models;;", ';');

			Assert.That(result, Is.EqualTo(new[]
			{
				@"C:\Unity\cloisim\models",
				@"D:\extra\models"
			}));
		}

		[Test]
		public void SplitPathList_UnixPaths_SplitsOnColonAndRemovesEmptyEntries()
		{
			var result = CLOiSimEnv.SplitPathList("/a/b:/c/d::/e", ':');

			Assert.That(result, Is.EqualTo(new[] { "/a/b", "/c/d", "/e" }));
		}

		[Test]
		public void SplitPathList_NullOrEmpty_ReturnsNull()
		{
			Assert.That(CLOiSimEnv.SplitPathList(null, ':'), Is.Null);
			Assert.That(CLOiSimEnv.SplitPathList(string.Empty, ';'), Is.Null);
		}

		[Test]
		public void GetPathList_UsesPlatformPathSeparator()
		{
			SetEnv(TestEnvVar, null);
			Assert.That(CLOiSimEnv.GetPathList(TestEnvVar), Is.Null);

			SetEnv(TestEnvVar, $"first{Path.PathSeparator}second{Path.PathSeparator}{Path.PathSeparator}third");
			Assert.That(CLOiSimEnv.GetPathList(TestEnvVar), Is.EqualTo(new[] { "first", "second", "third" }));
		}

		[Test]
		public void Get_ReturnsNullForUnsetOrEmpty_AndExactValueWhenSet()
		{
			SetEnv(TestEnvVar, null);
			Assert.That(CLOiSimEnv.Get(TestEnvVar), Is.Null);

			SetEnv(TestEnvVar, string.Empty);
			Assert.That(CLOiSimEnv.Get(TestEnvVar), Is.Null);

			SetEnv(TestEnvVar, "custom_value");
			Assert.That(CLOiSimEnv.Get(TestEnvVar), Is.EqualTo("custom_value"));
		}

		[Test]
		public void IsSet_MatchesDefaultAndCustomFlagValues()
		{
			SetEnv(TestEnvVar, null);
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar), Is.False);
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar, "0"), Is.False);

			SetEnv(TestEnvVar, "1");
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar), Is.True);
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar, "0"), Is.False);

			SetEnv(TestEnvVar, "0");
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar), Is.False);
			Assert.That(CLOiSimEnv.IsSet(TestEnvVar, "0"), Is.True);
		}

		[Test]
		public void TryGetInt_ParsesValidAndNegative_AndRejectsInvalidValues()
		{
			SetEnv(TestEnvVar, null);
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out var value), Is.False);
			Assert.That(value, Is.EqualTo(0));

			SetEnv(TestEnvVar, string.Empty);
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out value), Is.False);
			Assert.That(value, Is.EqualTo(0));

			SetEnv(TestEnvVar, "42");
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out value), Is.True);
			Assert.That(value, Is.EqualTo(42));

			SetEnv(TestEnvVar, "-17");
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out value), Is.True);
			Assert.That(value, Is.EqualTo(-17));

			SetEnv(TestEnvVar, "3.14");
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out value), Is.False);

			SetEnv(TestEnvVar, "abc");
			Assert.That(CLOiSimEnv.TryGetInt(TestEnvVar, out value), Is.False);
		}

		[Test]
		public void TryGetDouble_ParsesInvariantDecimalsAndNegatives_AndRejectsInvalidValues()
		{
			SetEnv(TestEnvVar, null);
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out var value), Is.False);
			Assert.That(value, Is.EqualTo(0d));

			SetEnv(TestEnvVar, string.Empty);
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out value), Is.False);
			Assert.That(value, Is.EqualTo(0d));

			SetEnv(TestEnvVar, "33.5");
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out value), Is.True);
			Assert.That(value, Is.EqualTo(33.5d).Within(1e-9));

			SetEnv(TestEnvVar, "-0.25");
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out value), Is.True);
			Assert.That(value, Is.EqualTo(-0.25d).Within(1e-9));

			SetEnv(TestEnvVar, "1.5e-2");
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out value), Is.True);
			Assert.That(value, Is.EqualTo(0.015d).Within(1e-9));

			SetEnv(TestEnvVar, "not-a-number");
			Assert.That(CLOiSimEnv.TryGetDouble(TestEnvVar, out value), Is.False);
		}
	}

	public class SimulationServiceTests
	{
		private string _originalPortEnv;

		[SetUp]
		public void SetUp()
		{
			_originalPortEnv = Environment.GetEnvironmentVariable(CLOiSimEnv.ServicePort);
			Environment.SetEnvironmentVariable(CLOiSimEnv.ServicePort, null);
		}

		[TearDown]
		public void TearDown()
		{
			Environment.SetEnvironmentVariable(CLOiSimEnv.ServicePort, _originalPortEnv);
		}

		[TestCase("abc")]
		[TestCase("0")]
		[TestCase("-1")]
		[TestCase("65536")]
		[TestCase("999999")]
		public void ResolveInitialPort_InvalidOrOutOfRange_FallsBackToDefaultWithWarning(string envValue)
		{
			const int defaultPort = 8080;

			var port = SimulationService.ResolveInitialPort(envValue, defaultPort, out var warning);

			Assert.That(port, Is.EqualTo(defaultPort));
			Assert.That(warning, Is.Not.Null.And.Not.Empty);
			Assert.That(warning, Does.Contain(envValue));
		}

		[TestCase(null)]
		[TestCase("")]
		public void ResolveInitialPort_UnsetOrEmpty_UsesDefaultWithoutWarning(string envValue)
		{
			const int defaultPort = 8080;

			var port = SimulationService.ResolveInitialPort(envValue, defaultPort, out var warning);

			Assert.That(port, Is.EqualTo(defaultPort));
			Assert.That(warning, Is.Null);
		}

		[TestCase("1", 1)]
		[TestCase("8080", 8080)]
		[TestCase("65535", 65535)]
		public void ResolveInitialPort_ValidBoundaries_AcceptedWithoutWarning(string envValue, int expectedPort)
		{
			var port = SimulationService.ResolveInitialPort(envValue, 8080, out var warning);

			Assert.That(port, Is.EqualTo(expectedPort));
			Assert.That(warning, Is.Null);
		}

		[Test]
		public void Constructor_WhenRequestedPortIsBusy_AutoSwitchesToHigherFreePort()
		{
			var listener = new TcpListener(IPAddress.Any, 0);
			SimulationService service = null;

			try
			{
				listener.Start();
				var occupiedPort = ((IPEndPoint)listener.LocalEndpoint).Port;

				service = new SimulationService(occupiedPort);

				Assert.That(service.IsStarted(), Is.True);
				Assert.That(service.ServicePort, Is.GreaterThan(occupiedPort));
				Assert.That(service.PortSwitchMessage, Is.Not.Null.And.Not.Empty);
			}
			finally
			{
				service?.Dispose();
				listener.Stop();
			}
		}
	}

	public class ConcurrentBufferPoolTests
	{
		private static readonly FieldInfo PooledBytesField =
			typeof(ConcurrentBufferPool).GetField("_pooledBytes", BindingFlags.Instance | BindingFlags.NonPublic);

		private static readonly FieldInfo MaxSizeLog2Field =
			typeof(ConcurrentBufferPool).GetField("_maxSizeLog2", BindingFlags.Instance | BindingFlags.NonPublic);

		private static long GetPooledBytes(ConcurrentBufferPool pool)
		{
			Assert.That(PooledBytesField, Is.Not.Null);
			return (long)PooledBytesField.GetValue(pool);
		}

		private static int GetMaxSizeLog2(ConcurrentBufferPool pool)
		{
			Assert.That(MaxSizeLog2Field, Is.Not.Null);
			return (int)MaxSizeLog2Field.GetValue(pool);
		}

		[TestCase(0, 256)]
		[TestCase(1, 256)]
		[TestCase(256, 256)]
		[TestCase(257, 512)]
		[TestCase(1024, 1024)]
		public void Take_RoundsUpToPowerOfTwo_WithMinimum256Bytes(int requestedSize, int expectedLength)
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: 4096);

			var buffer = pool.Take(requestedSize);

			Assert.That(buffer.Length, Is.EqualTo(expectedLength));
		}

		[Test]
		public void ReturnAndTake_ReusesPooledBufferInstance()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: 4096);

			var first = pool.Take(300);
			pool.Return(first);
			Assert.That(GetPooledBytes(pool), Is.EqualTo(512));

			var second = pool.Take(300);
			Assert.That(second, Is.SameAs(first));
			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));
		}

		[Test]
		public void Take_OversizedRequest_AllocatesExactSizeAndIsNotPooledOnReturn()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 8192, maxBufferSize: 1024);

			var exactOversized = pool.Take(1500);
			Assert.That(exactOversized.Length, Is.EqualTo(1500));
			pool.Return(exactOversized);
			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));

			var powerOfTwoOversized = pool.Take(2048);
			Assert.That(powerOfTwoOversized.Length, Is.EqualTo(2048));
			pool.Return(powerOfTwoOversized);
			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));
		}

		[Test]
		public void Return_IgnoresNullEmptyNonPowerOfTwoAndTooSmallArrays()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: 4096);

			pool.Return(null);
			pool.Return(Array.Empty<byte>());
			pool.Return(new byte[300]);
			pool.Return(new byte[128]);

			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));
		}

		[Test]
		public void Return_EnforcesMaxPooledBytesCap()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 512, maxBufferSize: 1024);

			var a = pool.Take(256);
			var b = pool.Take(256);
			var c = pool.Take(256);

			pool.Return(a);
			pool.Return(b);
			pool.Return(c);

			Assert.That(GetPooledBytes(pool), Is.EqualTo(512));

			var reused1 = pool.Take(256);
			var reused2 = pool.Take(256);
			var fresh = pool.Take(256);

			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));
			Assert.That(reused1, Is.SameAs(a).Or.SameAs(b));
			Assert.That(reused2, Is.SameAs(a).Or.SameAs(b));
			Assert.That(fresh, Is.Not.SameAs(c));
		}

		[Test]
		public void Constructor_IntMaxValueMaxBufferSize_ClampsMaxSizeLog2WithoutOverflow()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: int.MaxValue);

			Assert.That(GetMaxSizeLog2(pool), Is.EqualTo(30));

			var buffer = pool.Take(512);
			Assert.That(buffer.Length, Is.EqualTo(512));
		}

		[Test]
		public void Take_NegativeSize_ThrowsArgumentOutOfRangeException()
		{
			using var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: 4096);

			Assert.Throws<ArgumentOutOfRangeException>(() => pool.Take(-1));
		}

		[Test]
		public void ConcurrentTakeAndReturn_StressTest_CompletesCleanlyWithNonNegativePooledBytes()
		{
			const long maxPooledBytes = 64 * 1024;
			using var pool = new ConcurrentBufferPool(maxPooledBytes: maxPooledBytes, maxBufferSize: 4096);
			var sizes = new[] { 0, 64, 256, 500, 1024, 2048, 4096, 5000 };

			var tasks = new Task[8];
			for (var t = 0; t < tasks.Length; t++)
			{
				var taskId = t;
				tasks[t] = Task.Run(() =>
				{
					for (var i = 0; i < 2000; i++)
					{
						var size = sizes[(i + taskId) % sizes.Length];
						var buffer = pool.Take(size);
						Assert.That(buffer.Length, Is.GreaterThanOrEqualTo(size));
						if (buffer.Length > 0)
						{
							buffer[0] = (byte)(i & 0xFF);
						}
						pool.Return(buffer);
					}
				});
			}

			Task.WaitAll(tasks);

			var pooledBytes = GetPooledBytes(pool);
			Assert.That(pooledBytes, Is.GreaterThanOrEqualTo(0));
			Assert.That(pooledBytes, Is.LessThanOrEqualTo(maxPooledBytes));
		}

		[Test]
		public void Dispose_EmptiesBucketsAndResetsPooledBytes()
		{
			var pool = new ConcurrentBufferPool(maxPooledBytes: 4096, maxBufferSize: 1024);
			var buffer = pool.Take(512);
			pool.Return(buffer);
			Assert.That(GetPooledBytes(pool), Is.EqualTo(512));

			pool.Dispose();

			Assert.That(GetPooledBytes(pool), Is.EqualTo(0));
			Assert.That(pool.Take(512), Is.Not.SameAs(buffer));
		}
	}

	public class CLOiSimPluginThreadTests
	{
		[Test]
		public void SleepUnlessStopped_WakesPromptlyWhenRequestStopIsCalled()
		{
			var pluginThread = new CLOiSimPluginThread();
			using var workerEntered = new ManualResetEventSlim(false);
			bool? sleepResult = null;
			long elapsedMs = -1;

			try
			{
				pluginThread.Add((ushort)0, _ =>
				{
					workerEntered.Set();
					var sw = Stopwatch.StartNew();
					sleepResult = pluginThread.SleepUnlessStopped(5000);
					sw.Stop();
					elapsedMs = sw.ElapsedMilliseconds;
				});

				pluginThread.Start();
				Assert.That(workerEntered.Wait(2000), Is.True, "Worker thread did not start in time");
				Thread.Sleep(20);

				pluginThread.RequestStop();
				Assert.That(pluginThread.TryJoinStep(1000), Is.True, "Worker thread did not join after stop");

				Assert.That(sleepResult, Is.False);
				Assert.That(elapsedMs, Is.GreaterThanOrEqualTo(0).And.LessThan(500));
			}
			finally
			{
				pluginThread.RequestStop();
				pluginThread.TryJoinStep(1000);
			}
		}

		[Test]
		public void TryJoinStep_EnforcesSharedDeadlineAcrossMultipleThreads()
		{
			var pluginThread = new CLOiSimPluginThread();
			const int workerCount = 4;
			using var started = new CountdownEvent(workerCount);
			using var releaseWorkers = new ManualResetEventSlim(false);

			try
			{
				for (ushort i = 0; i < workerCount; i++)
				{
					pluginThread.Add(i, _ =>
					{
						started.Signal();
						releaseWorkers.Wait(3000);
					});
				}

				pluginThread.Start();
				Assert.That(started.Wait(2000), Is.True, "All worker threads should start promptly");

				pluginThread.RequestStop();
				var sw = Stopwatch.StartNew();
				var stopped = pluginThread.TryJoinStep(60);
				sw.Stop();

				Assert.That(stopped, Is.False);
				Assert.That(sw.ElapsedMilliseconds, Is.LessThan(180));
			}
			finally
			{
				releaseWorkers.Set();
				pluginThread.RequestStop();
				Assert.That(pluginThread.TryJoinStep(2000), Is.True, "All worker threads should exit after release");
			}
		}

		[Test]
		public void PostDispose_SleepUnlessStoppedReturnsFalse_AndStartDoesNotThrow()
		{
			var pluginThread = new CLOiSimPluginThread();
			pluginThread.Add((ushort)0, _ => { });
			pluginThread.Start();
			pluginThread.RequestStop();

			Assert.That(pluginThread.TryJoinStep(1000), Is.True);

			var sleepResult = true;
			Assert.DoesNotThrow(() => sleepResult = pluginThread.SleepUnlessStopped(10));
			Assert.That(sleepResult, Is.False);

			Assert.DoesNotThrow(() => pluginThread.Start());
			Assert.That(pluginThread.IsRunning, Is.False);
		}
	}
}

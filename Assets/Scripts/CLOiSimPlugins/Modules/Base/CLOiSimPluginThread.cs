/*
 * Copyright (c) 2020 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.Threading;
using System;
using UnityEngine;
using messages = cloisim.msgs;
using Stopwatch = System.Diagnostics.Stopwatch;
using Any = cloisim.msgs.Any;

public class CLOiSimPluginThread : IDisposable
{
	// --- Idle-freeze diagnostics ---
	/// <summary>Sender idle-yield iterations (accumulated; reset by dump).</summary>
	public static long SenderYields => Interlocked.Read(ref s_senderYields);
	private static long s_senderYields;
	public static long ResetSenderYields() => Interlocked.Exchange(ref s_senderYields, 0);

	/// <summary>Receiver idle-yield iterations (accumulated; reset by dump).</summary>
	public static long ReceiverYields => Interlocked.Read(ref s_receiverYields);
	private static long s_receiverYields;
	public static long ResetReceiverYields() => Interlocked.Exchange(ref s_receiverYields, 0);

	public class ParamObject
	{
		public ushort targetPort;
		public object param;

		public ParamObject(in ushort targetPort, in object parameter)
		{
			this.targetPort = targetPort;
			param = parameter;
		}
	}

	private List<(Thread, ParamObject)> _threadList = new();

	// volatile: read in tight Sender/Receiver/Service loops, written from the main
	// thread (RequestStop); guarantees worker loops observe the stop and exit.
	private volatile bool _runningThread = true;
	public bool IsRunning => _runningThread;

	// Signaled by RequestStop() so long idle sleeps in worker loops (see
	// SleepUnlessStopped) wake immediately instead of holding up teardown joins.
	private readonly ManualResetEventSlim _stopSignal = new(false);
	// Main thread only. Set once TryJoinStep confirms every worker exited, since
	// Dispose() runs before the join and a live worker may still be in Wait().
	private bool _stopSignalDisposed = false;

	public delegate void RefAction<T1, T2, T3>(in T1 arg1, in T2 arg2, ref T3 arg3);
	public delegate void RefAction<T1, T2>(in T1 arg1, ref T2 arg3);

	public RefAction<string, Any, DeviceMessage> HandleRequestTypeValue = delegate (in string requestType, in Any requestValue, ref DeviceMessage response) { };
	public RefAction<string, List<messages.Param>, DeviceMessage> HandleRequestTypeChildren = delegate (in string requestType, in List<messages.Param> requestChildren, ref DeviceMessage response) { };

	~CLOiSimPluginThread()
	{
		// Debug.Log("Destroy Thread");
		// Only flip the flag here: _stopSignal's wait handle may already be finalized.
		_runningThread = false;
	}

	public virtual void Dispose()
	{
		// Debug.Log("Dispose Thread");
		RequestStop();
	}

	public bool Add(in ushort targetPortForThread, in ParameterizedThreadStart function, in object pluginObject = null)
	{
		if (function != null)
		{
			// Registers the thread with the Unity Profiler so it shows up in the Timeline.
			var body = function;
			var threadName = $"{(pluginObject as UnityEngine.Object)?.name ?? function.Method.DeclaringType?.Name}.{function.Method.Name}:{targetPortForThread}";
			var thread = new Thread(param =>
			{
				UnityEngine.Profiling.Profiler.BeginThreadProfiling("CLOiSim.Plugin", threadName);
				try
				{
					body(param);
				}
				finally
				{
					UnityEngine.Profiling.Profiler.EndThreadProfiling();
				}
			})
			{
				IsBackground = true
			};
			var paramObject = new ParamObject(targetPortForThread, pluginObject);
			// thread.Priority = System.Threading.ThreadPriority.AboveNormal;
			_threadList.Add((thread, paramObject));
			return true;
		}

		return false;
	}

	public void Start()
	{
		_runningThread = true;
		_stopSignal.Reset();

		foreach (var threadTuple in _threadList)
		{
			var thread = threadTuple.Item1;
			if (thread != null && !thread.IsAlive)
			{
				var threadObject = threadTuple.Item2;
				thread.Start(threadObject);
			}
		}
	}

	public void RequestStop()
	{
		_runningThread = false;
		if (!_stopSignalDisposed)
		{
			_stopSignal.Set();
		}
		GC.SuppressFinalize(this);
	}

	/// <summary>
	/// Sleep for up to millisecondsTimeout, returning early once RequestStop() is called.
	/// Returns false when woken by a stop request.
	/// </summary>
	public bool SleepUnlessStopped(in int millisecondsTimeout)
	{
		return !_stopSignal.Wait(millisecondsTimeout);
	}

	/// <summary>
	/// Join all worker threads against one shared deadline, so the total wait is
	/// bounded by joinTimeoutMs rather than joinTimeoutMs per thread.
	/// </summary>
	public bool TryJoinStep(in int joinTimeoutMs = 50)
	{
		var allStopped = true;
		var deadline = Stopwatch.StartNew();
		foreach (var threadTuple in _threadList)
		{
			var thread = threadTuple.Item1;

			if (thread == null) continue;
			if (!thread.IsAlive) continue;

			var remainingMs = Math.Max(0, joinTimeoutMs - (int)deadline.ElapsedMilliseconds);
			if (!thread.Join(remainingMs))
			{
#if UNITY_EDITOR
				Debug.LogWarning($"Thread({thread.ManagedThreadId}) did not stop within {joinTimeoutMs}ms");
#endif
			}

			if (thread.IsAlive)
				allStopped = false;
		}

		if (allStopped)
		{
#if UNITY_EDITOR
			Debug.LogWarning($"All Thread stopped!!");
#endif
			_threadList.Clear();

			if (!_runningThread && !_stopSignalDisposed)
			{
				_stopSignalDisposed = true;
				_stopSignal.Dispose();
			}
		}

		return allStopped;
	}

	public void Sender(Publisher publisher, Device device)
	{
		if (publisher == null)
		{
			Debug.LogWarning("Publisher is null");
			return;
		}

		var sw = new Stopwatch();
		while (IsRunning && device != null)
		{
			// Isolate per-message faults: an uncaught exception here (e.g. a transient
			// NetMQ/socket error) would otherwise kill this entire while loop, silently
			// ending the sender thread. Generation (Device.DeviceThreadTx) keeps running
			// and publishHz logs keep looking healthy, but nothing ever reaches the wire
			// again and "Transporting Time Seconds" freezes at its last value forever.
			try
			{
				if (device.PopDeviceMessage(out var dataStreamToSend))
				{
					var t0 = Stopwatch.GetTimestamp();
					if (publisher.Publish(dataStreamToSend))
					{
						var t1 = Stopwatch.GetTimestamp();
						var transportingTime = (float)((t1 - t0) / (double)Stopwatch.Frequency);
						// Debug.Log($"{transportingTime:F5}");
						device.SetTransportedTime(transportingTime);
					}

					// Return to pool for reuse — avoids per-frame MemoryStream allocation
					Device.ReturnDeviceMessage(dataStreamToSend);
				}
				else
				{
					Interlocked.Increment(ref s_senderYields);
					Thread.Yield();
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[CLOiSimPluginThread] Sender threw; dropping this message: {e.Message}");
			}
		}
	}

	public void Receiver(Subscriber subscriber, Device device)
	{
		if (subscriber == null)
		{
			Debug.LogWarning("Subscriber is null");
			return;
		}

		while (IsRunning && device != null)
		{
			// Isolate per-message faults — see the matching comment in Sender() above.
			try
			{
				var receivedData = subscriber.Subscribe();
				if (receivedData != null)
				{
					device.PushDeviceMessage(receivedData);
				}
				else
				{
					Interlocked.Increment(ref s_receiverYields);
					Thread.Yield();
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning($"[CLOiSimPluginThread] Receiver threw; dropping this message: {e.Message}");
			}
		}
	}

	public void Service(Responsor responsor)
	{
		if (responsor == null)
		{
			Debug.LogWarning("Responsor is null");
			return;
		}

		var dmResponse = new DeviceMessage();
		while (IsRunning)
		{
			byte[] receivedBuffer = null;
			try
			{
				receivedBuffer = responsor.ReceiveRequest();
			}
			catch (ObjectDisposedException)
			{
				break;
			}

			if (receivedBuffer != null)
			{
				var requestMessage = ParseMessageParam(receivedBuffer);

				if (requestMessage != null && dmResponse != null)
				{
					// Extract first key-value pair from Params map as the request type/value
					string requestName = null;
					Any requestValue = null;
					foreach (var entry in requestMessage.Params)
					{
						requestName = entry.Key;
						requestValue = entry.Value;
						break;
					}

					HandleRequestTypeValue(requestName ?? string.Empty, requestValue, ref dmResponse);
					HandleRequestTypeChildren(requestName ?? string.Empty, requestMessage.Childrens, ref dmResponse);
				}
				else
				{
					Debug.Log("DeviceMessage for response or requestMessage is null");
				}

				try
				{
					responsor.SendResponse(dmResponse);
				}
				catch (ObjectDisposedException)
				{
					break;
				}
			}

			Thread.Yield();
		}
		dmResponse.Dispose();
	}

	public static messages.Param ParseMessageParam(in byte[] infoBuffer)
	{
		if (infoBuffer != null)
		{
			var deviceMessage = new DeviceMessage();
			deviceMessage.SetMessage(infoBuffer);
			return deviceMessage.GetMessage<messages.Param>();
		}

		return null;
	}

	public static void Wait(in int iteration = 1)
	{
		Thread.SpinWait(iteration);
	}

	public static void Sleep(in int millisecondsTimeout = 1)
	{
		Thread.Sleep(millisecondsTimeout);
	}
}
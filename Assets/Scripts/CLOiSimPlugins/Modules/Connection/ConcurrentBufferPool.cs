/*
 * Copyright (c) 2026 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Collections.Concurrent;
using System.Threading;
using NetMQ;

/// <summary>
/// Thread-safe NetMQ buffer pool.
/// NetMQ takes a buffer on the sending thread and returns it on its I/O thread.
/// NetMQ's own BufferManagerBufferPool relies on Mono's BufferManager, which has no
/// locking and corrupts its lists under that pattern (NullReferenceException in Publish).
/// Buffers are pooled in power-of-two size classes; requests above the largest class
/// are allocated directly and not pooled.
/// </summary>
public sealed class ConcurrentBufferPool : IBufferPool
{
	private const int MinSizeLog2 = 8; // 256 B

	private readonly int _maxSizeLog2;
	private readonly long _maxPooledBytes;
	private readonly ConcurrentQueue<byte[]>[] _buckets;
	private long _pooledBytes = 0;

	public ConcurrentBufferPool(in long maxPooledBytes, in int maxBufferSize)
	{
		_maxPooledBytes = maxPooledBytes;
		_maxSizeLog2 = Math.Min(30, Math.Max(MinSizeLog2, CeilLog2(maxBufferSize)));
		_buckets = new ConcurrentQueue<byte[]>[_maxSizeLog2 - MinSizeLog2 + 1];
		for (var i = 0; i < _buckets.Length; i++)
		{
			_buckets[i] = new ConcurrentQueue<byte[]>();
		}
	}

	public byte[] Take(int size)
	{
		if (size < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(size));
		}

		var sizeLog2 = Math.Max(MinSizeLog2, CeilLog2(size));
		if (sizeLog2 > _maxSizeLog2)
		{
			return new byte[size];
		}

		if (_buckets[sizeLog2 - MinSizeLog2].TryDequeue(out var buffer))
		{
			Interlocked.Add(ref _pooledBytes, -buffer.Length);
			return buffer;
		}

		return new byte[1 << sizeLog2];
	}

	public void Return(byte[] buffer)
	{
		if (buffer == null)
		{
			return;
		}

		var length = buffer.Length;
		if (length == 0 || (length & (length - 1)) != 0)
		{
			return; // not one of ours
		}

		var sizeLog2 = CeilLog2(length);
		if (sizeLog2 < MinSizeLog2 || sizeLog2 > _maxSizeLog2)
		{
			return;
		}

		if (Interlocked.Add(ref _pooledBytes, length) > _maxPooledBytes)
		{
			Interlocked.Add(ref _pooledBytes, -length);
			return; // pool full: let the GC reclaim it
		}

		_buckets[sizeLog2 - MinSizeLog2].Enqueue(buffer);
	}

	public void Dispose()
	{
		foreach (var bucket in _buckets)
		{
			while (bucket.TryDequeue(out _)) { }
		}
		Interlocked.Exchange(ref _pooledBytes, 0);
	}

	private static int CeilLog2(int value)
	{
		if (value <= 1)
		{
			return 0;
		}

		var log2 = 0;
		var v = (uint)(value - 1);
		while (v != 0)
		{
			v >>= 1;
			log2++;
		}
		return log2;
	}
}

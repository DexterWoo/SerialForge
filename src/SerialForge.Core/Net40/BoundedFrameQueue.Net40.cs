using System;
using System.Collections.Generic;
using System.Threading;
using SerialForge.Core.Framing;
using SerialForge.Core.Time;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Thread-safe bounded ring queue of <see cref="FrameLease"/> items for <c>net40</c>.
    /// Evicts and immediately disposes the oldest frame when full so pooled buffers never leak.
    /// </summary>
    internal sealed class BoundedFrameQueue : IDisposable
    {
        private readonly int _capacity;
        private readonly object _gate = new object();
        private readonly Queue<FrameLease> _items;
        private bool _completed;
        private Exception? _completionError;
        private bool _disposed;

        public BoundedFrameQueue(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
            _items = new Queue<FrameLease>(Math.Min(capacity, 64));
        }

        public bool EnqueueOrDropOldest(FrameLease lease, out bool droppedOldest)
        {
            droppedOldest = false;
            FrameLease? evicted = null;

            lock (_gate)
            {
                if (_completed || _disposed)
                {
                    lease.Dispose();
                    return false;
                }

                if (_items.Count >= _capacity)
                {
                    evicted = _items.Dequeue();
                    droppedOldest = true;
                }

                _items.Enqueue(lease);
                Monitor.Pulse(_gate);
            }

            evicted?.Dispose();
            return true;
        }

        public bool TryDequeue(out FrameLease? lease, int timeoutMs, CancellationToken cancellationToken = default)
        {
            lease = null;
            long deadlineMs = timeoutMs == Timeout.Infinite
                ? long.MaxValue
                : MonotonicClock.GetTimestampMs() + Math.Max(0, timeoutMs);

            using (cancellationToken.Register(WakeWaiters, this))
            {
                lock (_gate)
                {
                    while (true)
                    {
                        if (_items.Count > 0)
                        {
                            lease = _items.Dequeue();
                            return true;
                        }

                        if (_disposed)
                            return false;

                        if (_completed)
                        {
                            if (_completionError != null)
                                throw _completionError;
                            return false;
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        int waitMs;
                        if (timeoutMs == Timeout.Infinite)
                        {
                            waitMs = 200;
                        }
                        else
                        {
                            long remaining = deadlineMs - MonotonicClock.GetTimestampMs();
                            if (remaining <= 0)
                                return false;
                            waitMs = (int)Math.Min(remaining, 200);
                        }

                        Monitor.Wait(_gate, waitMs);
                    }
                }
            }
        }

        public void Complete(Exception? error = null)
        {
            lock (_gate)
            {
                if (_completed) return;
                _completed = true;
                _completionError = error;
                Monitor.PulseAll(_gate);
            }
        }

        public void Dispose()
        {
            List<FrameLease>? toDispose = null;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _completed = true;
                if (_items.Count > 0)
                {
                    toDispose = new List<FrameLease>(_items.Count);
                    while (_items.Count > 0)
                    {
                        toDispose.Add(_items.Dequeue());
                    }
                }
                Monitor.PulseAll(_gate);
            }

            if (toDispose != null)
            {
                for (int i = 0; i < toDispose.Count; i++)
                {
                    toDispose[i].Dispose();
                }
            }
        }

        private static void WakeWaiters(object? state)
        {
            var self = (BoundedFrameQueue)state!;
            lock (self._gate)
            {
                Monitor.PulseAll(self._gate);
            }
        }
    }
}

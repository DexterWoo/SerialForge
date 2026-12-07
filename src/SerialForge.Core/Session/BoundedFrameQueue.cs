using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Framing;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Thread-safe bounded FIFO queue of <see cref="FrameLease"/> instances with drop-oldest eviction
    /// that guarantees evicted leases are disposed immediately so pooled arrays never leak.
    /// </summary>
    internal sealed class BoundedFrameQueue : IDisposable
    {
        private readonly object _gate = new object();
        private readonly FrameLease?[] _buffer;
        private readonly LinkedList<TaskCompletionSource<FrameLease>> _readers = new LinkedList<TaskCompletionSource<FrameLease>>();
        private int _head;
        private int _tail;
        private int _count;
        private bool _completed;
        private Exception? _completionError;
        private bool _disposed;

        public BoundedFrameQueue(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _buffer = new FrameLease?[capacity];
        }

        internal int PendingReaderCount
        {
            get
            {
                lock (_gate) return _readers.Count;
            }
        }

        public bool EnqueueOrDropOldest(FrameLease lease, out bool droppedOldest)
        {
            droppedOldest = false;

            while (true)
            {
                FrameLease? evicted = null;
                TaskCompletionSource<FrameLease>? directReader = null;

                lock (_gate)
                {
                    if (_completed || _disposed)
                    {
                        evicted = lease;
                    }
                    else
                    {
                        while (_readers.Count > 0)
                        {
                            var first = _readers.First!;
                            _readers.RemoveFirst();
                            if (!first.Value.Task.IsCompleted)
                            {
                                directReader = first.Value;
                                break;
                            }
                        }

                        if (directReader == null)
                        {
                            if (_count == _buffer.Length)
                            {
                                evicted = _buffer[_head];
                                _buffer[_head] = null;
                                _head = (_head + 1) % _buffer.Length;
                                _count--;
                                droppedOldest = true;
                            }

                            _buffer[_tail] = lease;
                            _tail = (_tail + 1) % _buffer.Length;
                            _count++;
                        }
                    }
                }

                evicted?.Dispose();

                if (directReader == null)
                {
                    return !(_completed || _disposed);
                }

                if (directReader.TrySetResult(lease))
                {
                    return true;
                }
            }
        }

        public async ValueTask<FrameLease> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TaskCompletionSource<FrameLease> readerTcs;
            LinkedListNode<TaskCompletionSource<FrameLease>> node;
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(BoundedFrameQueue));

                if (_count > 0)
                {
                    FrameLease item = _buffer[_head]!;
                    _buffer[_head] = null;
                    _head = (_head + 1) % _buffer.Length;
                    _count--;
                    return item;
                }

                if (_completed)
                {
                    if (_completionError != null) throw _completionError;
                    throw new OperationCanceledException("Unsolicited frame stream has completed.");
                }

                readerTcs = new TaskCompletionSource<FrameLease>(TaskCreationOptions.RunContinuationsAsynchronously);
                node = _readers.AddLast(readerTcs);
            }

            if (cancellationToken.CanBeCanceled)
            {
                using var reg = cancellationToken.Register(
                    static state =>
                    {
                        var ctx = ((BoundedFrameQueue Queue, LinkedListNode<TaskCompletionSource<FrameLease>> Node))state!;
                        ctx.Queue.CancelWaiter(ctx.Node);
                    },
                    (this, node));
                return await readerTcs.Task.ConfigureAwait(false);
            }

            return await readerTcs.Task.ConfigureAwait(false);
        }

        public void Complete(Exception? error = null)
        {
            List<TaskCompletionSource<FrameLease>>? pendingReaders = null;

            lock (_gate)
            {
                if (_completed) return;
                _completed = true;
                _completionError = error;

                if (_readers.Count > 0)
                {
                    pendingReaders = new List<TaskCompletionSource<FrameLease>>(_readers.Count);
                    while (_readers.Count > 0)
                    {
                        var first = _readers.First!;
                        _readers.RemoveFirst();
                        pendingReaders.Add(first.Value);
                    }
                }
            }

            if (pendingReaders != null)
            {
                foreach (var r in pendingReaders)
                {
                    if (error != null) r.TrySetException(error);
                    else r.TrySetCanceled();
                }
            }
        }

        public void Dispose()
        {
            List<FrameLease>? leftoverFrames = null;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_count > 0)
                {
                    leftoverFrames = new List<FrameLease>(_count);
                    while (_count > 0)
                    {
                        var item = _buffer[_head];
                        _buffer[_head] = null;
                        _head = (_head + 1) % _buffer.Length;
                        _count--;
                        if (item != null) leftoverFrames.Add(item);
                    }
                }
            }

            Complete(new ObjectDisposedException(nameof(BoundedFrameQueue)));

            if (leftoverFrames != null)
            {
                foreach (var frame in leftoverFrames)
                {
                    frame.Dispose();
                }
            }
        }

        private void CancelWaiter(LinkedListNode<TaskCompletionSource<FrameLease>> node)
        {
            lock (_gate)
            {
                if (node.List == _readers)
                {
                    _readers.Remove(node);
                }
            }
            node.Value.TrySetCanceled();
        }
    }
}

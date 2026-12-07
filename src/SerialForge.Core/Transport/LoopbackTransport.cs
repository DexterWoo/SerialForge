using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SerialForge.Core.Transport
{
    /// <summary>
    /// Thread-safe in-memory UART simulator with configurable chunk fragmentation, programmatic responders,
    /// unsolicited RX injection, and simulated disconnect injection for hardware-free tests.
    /// </summary>
    public sealed class LoopbackTransport : IByteTransport
    {
        private readonly object _gate = new object();
        private readonly Func<ReadOnlyMemory<byte>, byte[]?>? _responder;
        private readonly int _rxChunkSize;
        private readonly Queue<byte> _rxQueue = new Queue<byte>();
        private readonly List<byte[]> _sentFrames = new List<byte[]>();
        private TaskCompletionSource<bool>? _signal;
        private Exception? _disconnectError;
        private bool _eof;
        private bool _isOpen;
        private bool _disposed;

        /// <summary>Initializes a loopback simulator with an optional responder callback and RX read chunk cap.</summary>
        public LoopbackTransport(Func<ReadOnlyMemory<byte>, byte[]?>? responder = null, int rxChunkSize = 0)
        {
            if (rxChunkSize < 0) throw new ArgumentOutOfRangeException(nameof(rxChunkSize));
            _responder = responder;
            _rxChunkSize = rxChunkSize;
        }

        /// <inheritdoc />
        public bool IsOpen
        {
            get { lock (_gate) return _isOpen && !_disposed; }
        }

        /// <summary>Gets a snapshot of all frames transmitted through <see cref="WriteAsync"/>.</summary>
        public IReadOnlyList<byte[]> SentFrames
        {
            get
            {
                lock (_gate) return _sentFrames.ToArray();
            }
        }

        /// <inheritdoc />
        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LoopbackTransport));
            lock (_gate)
            {
                _isOpen = true;
                _eof = false;
                _disconnectError = null;
            }
            return default;
        }

        /// <inheritdoc />
        public ValueTask CloseAsync(CancellationToken cancellationToken = default)
        {
            TaskCompletionSource<bool>? sig;
            lock (_gate)
            {
                _isOpen = false;
                _eof = true;
                sig = _signal;
                _signal = null;
            }
            sig?.TrySetResult(true);
            return default;
        }

        /// <inheritdoc />
        public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                TaskCompletionSource<bool> waitTcs;
                lock (_gate)
                {
                    if (_disposed) throw new ObjectDisposedException(nameof(LoopbackTransport));

                    if (_rxQueue.Count > 0)
                    {
                        int maxCount = destination.Length;
                        if (_rxChunkSize > 0 && _rxChunkSize < maxCount) maxCount = _rxChunkSize;
                        int take = Math.Min(_rxQueue.Count, maxCount);
                        CopyFromRxQueue(destination.Span, take);
                        return take;
                    }

                    if (_disconnectError != null)
                    {
                        throw _disconnectError;
                    }

                    if (_eof || !_isOpen)
                    {
                        return 0;
                    }

                    waitTcs = _signal ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                if (cancellationToken.CanBeCanceled)
                {
                    var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var reg = cancellationToken.Register(
                        static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
                        cancelTcs);
                    Task winner = await Task.WhenAny(waitTcs.Task, cancelTcs.Task).ConfigureAwait(false);
                    if (ReferenceEquals(winner, cancelTcs.Task))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                else
                {
                    await waitTcs.Task.ConfigureAwait(false);
                }
            }
        }

        private void CopyFromRxQueue(Span<byte> destination, int count)
        {
            for (int i = 0; i < count; i++)
            {
                destination[i] = _rxQueue.Dequeue();
            }
        }

        /// <inheritdoc />
        public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] copy = source.ToArray();
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(LoopbackTransport));
                if (!_isOpen) throw new InvalidOperationException("LoopbackTransport is not open.");
                if (_disconnectError != null) throw _disconnectError;
                _sentFrames.Add(copy);
            }

            byte[]? reply = _responder?.Invoke(copy);
            if (reply != null && reply.Length > 0)
            {
                InjectRx(reply);
            }

            return default;
        }

        /// <summary>Enqueues raw RX wire bytes to wake pending <see cref="ReadAsync"/> calls.</summary>
        public void InjectRx(ReadOnlySpan<byte> wireBytes)
        {
            if (wireBytes.IsEmpty) return;

            TaskCompletionSource<bool>? sig;
            lock (_gate)
            {
                if (_disposed) return;
                for (int i = 0; i < wireBytes.Length; i++)
                {
                    _rxQueue.Enqueue(wireBytes[i]);
                }
                sig = _signal;
                _signal = null;
            }
            sig?.TrySetResult(true);
        }

        /// <summary>Simulates a graceful EOF or abrupt transport failure (when <paramref name="error"/> is non-null).</summary>
        public void SimulateDisconnect(Exception? error = null)
        {
            TaskCompletionSource<bool>? sig;
            lock (_gate)
            {
                _eof = true;
                _disconnectError = error;
                _isOpen = false;
                sig = _signal;
                _signal = null;
            }
            sig?.TrySetResult(true);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            TaskCompletionSource<bool>? sig;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _isOpen = false;
                _eof = true;
                _rxQueue.Clear();
                sig = _signal;
                _signal = null;
            }
            sig?.TrySetResult(true);
        }

#if NET8_0_OR_GREATER
        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
#endif
    }
}

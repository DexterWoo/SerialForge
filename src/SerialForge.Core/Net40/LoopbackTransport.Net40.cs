using System;
using System.Collections.Generic;
using System.Threading;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Transport
{
    /// <summary>
    /// Deterministic in-memory <see cref="IByteTransport"/> for hardware-free testing on <c>net40</c>,
    /// supporting arbitrary chunk splitting, disconnect simulation, and fault injection.
    /// </summary>
    public sealed class LoopbackTransport : IByteTransport
    {
        private readonly object _gate = new object();
        private readonly Queue<byte[]> _incoming = new Queue<byte[]>();
        private readonly List<byte[]> _sentFrames = new List<byte[]>();
        private readonly AutoResetEvent _dataSignal = new AutoResetEvent(false);

        private byte[]? _currentChunk;
        private int _currentOffset;
        private bool _isOpen;
        private bool _eof;
        private Exception? _fault;
        private int _disposed;

        /// <summary>Initializes a new <see cref="LoopbackTransport"/>.</summary>
        public LoopbackTransport(bool startOpen = true)
        {
            _isOpen = startOpen;
        }

        /// <summary>Optional callback invoked synchronously whenever bytes are written by the session.</summary>
        public Action<byte[]>? OnTransmit { get; set; }

        /// <inheritdoc />
        public bool IsOpen => _isOpen && VolatileCompat.Read(ref _disposed) == 0;

        /// <summary>Gets a snapshot of all frames transmitted through this loopback transport.</summary>
        public IList<byte[]> SentFrames
        {
            get
            {
                lock (_gate)
                {
                    return new List<byte[]>(_sentFrames);
                }
            }
        }

        /// <inheritdoc />
        public void Open()
        {
            ThrowIfDisposed();
            lock (_gate)
            {
                _isOpen = true;
                _eof = false;
                _fault = null;
            }
        }

        /// <inheritdoc />
        public void Close()
        {
            lock (_gate)
            {
                _isOpen = false;
                _eof = true;
            }
            SafeSetSignal();
        }

        /// <summary>Enqueues raw bytes to be returned by subsequent <see cref="Read"/> calls.</summary>
        public void EnqueueIncoming(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            byte[] copy = new byte[data.Length];
            Buffer.BlockCopy(data, 0, copy, 0, data.Length);
            lock (_gate)
            {
                _incoming.Enqueue(copy);
            }
            SafeSetSignal();
        }

        /// <summary>Enqueues <paramref name="data"/> split into chunks of at most <paramref name="maxChunkSize"/> bytes.</summary>
        public void EnqueueIncomingChunked(byte[] data, int maxChunkSize)
        {
            if (maxChunkSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxChunkSize));
            if (data == null || data.Length == 0) return;

            lock (_gate)
            {
                for (int offset = 0; offset < data.Length; offset += maxChunkSize)
                {
                    int len = Math.Min(maxChunkSize, data.Length - offset);
                    byte[] slice = new byte[len];
                    Buffer.BlockCopy(data, offset, slice, 0, len);
                    _incoming.Enqueue(slice);
                }
            }
            SafeSetSignal();
        }

        /// <summary>Simulates a graceful peer disconnect (EOF).</summary>
        public void SimulateDisconnect()
        {
            lock (_gate)
            {
                _eof = true;
            }
            SafeSetSignal();
        }

        /// <summary>Simulates an abrupt I/O failure on the next <see cref="Read"/>.</summary>
        public void SimulateFault(Exception exception)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));
            lock (_gate)
            {
                _fault = exception;
            }
            SafeSetSignal();
        }

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            ThrowIfDisposed();
            if (count <= 0) return 0;

            int waitMs = timeoutMs <= 0 ? 1 : timeoutMs;
            while (true)
            {
                lock (_gate)
                {
                    if (_fault != null)
                        throw _fault;

                    if (_currentChunk == null && _incoming.Count > 0)
                    {
                        _currentChunk = _incoming.Dequeue();
                        _currentOffset = 0;
                    }

                    if (_currentChunk != null)
                    {
                        int available = _currentChunk.Length - _currentOffset;
                        int toCopy = Math.Min(available, count);
                        Buffer.BlockCopy(_currentChunk, _currentOffset, buffer, offset, toCopy);
                        _currentOffset += toCopy;
                        if (_currentOffset >= _currentChunk.Length)
                        {
                            _currentChunk = null;
                            _currentOffset = 0;
                        }
                        if (_incoming.Count > 0 || _currentChunk != null)
                        {
                            SafeSetSignal();
                        }
                        return toCopy;
                    }

                    if (_eof || !_isOpen || VolatileCompat.Read(ref _disposed) != 0)
                    {
                        return -1;
                    }
                }

                try
                {
                    if (!_dataSignal.WaitOne(waitMs))
                    {
                        return 0;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return -1;
                }
            }
        }

        /// <inheritdoc />
        public void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            lock (_gate)
            {
                if (!_isOpen || _eof)
                    throw new TransportDisconnectedException("Loopback transport is closed.");
                if (_fault != null)
                    throw _fault;
            }

            byte[] copy = new byte[count];
            if (count > 0)
            {
                Buffer.BlockCopy(buffer, offset, copy, 0, count);
            }

            lock (_gate)
            {
                _sentFrames.Add(copy);
            }

            OnTransmit?.Invoke(copy);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            lock (_gate)
            {
                _isOpen = false;
                _eof = true;
            }
            SafeSetSignal();
            try
            {
                _dataSignal.Close();
            }
            catch
            {
                // Ignore close races.
            }
        }

        private void SafeSetSignal()
        {
            try
            {
                _dataSignal.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void ThrowIfDisposed()
        {
            if (VolatileCompat.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(LoopbackTransport));
        }
    }
}

using System;
using System.IO;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Transport
{
    /// <summary>
    /// Wraps any readable/writable <see cref="Stream"/> as an <see cref="IByteTransport"/> on <c>net40</c>.
    /// </summary>
    public sealed class StreamByteTransport : IByteTransport
    {
        private readonly Stream _stream;
        private readonly bool _leaveOpen;
        private readonly bool _flushOnWrite;
        private int _disposed;
        private bool _isOpen = true;

        /// <summary>Initializes a new <see cref="StreamByteTransport"/> over <paramref name="stream"/>.</summary>
        public StreamByteTransport(Stream stream, bool leaveOpen = false, bool flushOnWrite = false)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _leaveOpen = leaveOpen;
            _flushOnWrite = flushOnWrite;
        }

        /// <inheritdoc />
        public bool IsOpen => _isOpen && VolatileCompat.Read(ref _disposed) == 0;

        /// <inheritdoc />
        public void Open()
        {
            ThrowIfDisposed();
            _isOpen = true;
        }

        /// <inheritdoc />
        public void Close()
        {
            _isOpen = false;
            if (!_leaveOpen)
            {
                _stream.Close();
            }
        }

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            ThrowIfDisposed();
            if (!_isOpen) return -1;

            if (_stream.CanTimeout && timeoutMs > 0)
            {
                try
                {
                    if (_stream.ReadTimeout != timeoutMs)
                    {
                        _stream.ReadTimeout = timeoutMs;
                    }
                }
                catch
                {
                    // Ignore streams that reject ReadTimeout mutation.
                }
            }

            try
            {
                int n = _stream.Read(buffer, offset, count);
                return n == 0 ? -1 : n;
            }
            catch (TimeoutException)
            {
                return 0;
            }
            catch (IOException) when (VolatileCompat.Read(ref _disposed) != 0 || !_isOpen)
            {
                return -1;
            }
            catch (ObjectDisposedException)
            {
                return -1;
            }
        }

        /// <inheritdoc />
        public void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            if (!_isOpen) throw new TransportDisconnectedException("Stream transport is closed.");
            _stream.Write(buffer, offset, count);
            if (_flushOnWrite)
            {
                _stream.Flush();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _isOpen = false;
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        private void ThrowIfDisposed()
        {
            if (VolatileCompat.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(StreamByteTransport));
        }
    }
}

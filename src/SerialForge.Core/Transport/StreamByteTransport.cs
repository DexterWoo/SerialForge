using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SerialForge.Core.Transport
{
    /// <summary>
    /// Adapts any <see cref="Stream"/> (e.g. <c>RJCP.SerialPortStream</c>, pipes, BLE streams, or custom streams)
    /// into an <see cref="IByteTransport"/>.
    /// </summary>
    public sealed class StreamByteTransport : IByteTransport
    {
        private readonly Stream _stream;
        private readonly bool _ownsStream;
        private readonly bool _flushOnWrite;
        private bool _isOpen;
        private bool _disposed;

        /// <summary>Wraps <paramref name="stream"/> as an <see cref="IByteTransport"/>.</summary>
        public StreamByteTransport(Stream stream, bool ownsStream = true, bool flushOnWrite = true)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _ownsStream = ownsStream;
            _flushOnWrite = flushOnWrite;
            _isOpen = stream.CanRead || stream.CanWrite;
        }

        /// <inheritdoc />
        public bool IsOpen => _isOpen && !_disposed;

        /// <inheritdoc />
        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(StreamByteTransport));
            _isOpen = true;
            return default;
        }

        /// <inheritdoc />
        public ValueTask CloseAsync(CancellationToken cancellationToken = default)
        {
            _isOpen = false;
            if (_ownsStream)
            {
                _stream.Close();
            }
            return default;
        }

        /// <inheritdoc />
        public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(StreamByteTransport));
            if (!_isOpen) return new ValueTask<int>(0);

#if NET8_0_OR_GREATER
            return _stream.ReadAsync(destination, cancellationToken);
#else
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)destination, out ArraySegment<byte> segment) &&
                segment.Array != null)
            {
                return new ValueTask<int>(_stream.ReadAsync(segment.Array, segment.Offset, segment.Count, cancellationToken));
            }
            return ReadPooledAsync(destination, cancellationToken);
#endif
        }

        /// <inheritdoc />
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(StreamByteTransport));
            if (!_isOpen) throw new InvalidOperationException("Transport is closed.");

#if NET8_0_OR_GREATER
            await _stream.WriteAsync(source, cancellationToken).ConfigureAwait(false);
#else
            if (MemoryMarshal.TryGetArray(source, out ArraySegment<byte> segment) && segment.Array != null)
            {
                await _stream.WriteAsync(segment.Array, segment.Offset, segment.Count, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(source.Length);
                try
                {
                    source.CopyTo(rented);
                    await _stream.WriteAsync(rented, 0, source.Length, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
#endif
            if (_flushOnWrite)
            {
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

#if !NET8_0_OR_GREATER
        private async ValueTask<int> ReadPooledAsync(Memory<byte> destination, CancellationToken cancellationToken)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(destination.Length);
            try
            {
                int read = await _stream.ReadAsync(rented, 0, destination.Length, cancellationToken).ConfigureAwait(false);
                if (read > 0)
                {
                    rented.AsSpan(0, read).CopyTo(destination.Span);
                }
                return read;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
#endif

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isOpen = false;
            if (_ownsStream)
            {
                _stream.Dispose();
            }
        }

#if NET8_0_OR_GREATER
        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            _isOpen = false;
            if (_ownsStream)
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
        }
#endif
    }
}

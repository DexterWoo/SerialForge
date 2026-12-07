using System;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Time;
using SerialForge.Core.Transport;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Transparent decorator wrapping any <see cref="IByteTransport"/> to log every TX and RX chunk to a <see cref="CaptureLogWriter"/>.
    /// </summary>
    public sealed class RecordingByteTransport : IByteTransport
    {
        private readonly IByteTransport _inner;
        private readonly CaptureLogWriter _writer;
        private readonly Func<long> _clockMs;
        private readonly bool _ownsInner;
        private readonly bool _ownsWriter;
        private bool _disposed;

        /// <summary>Wraps <paramref name="inner"/> so all TX and RX chunks are logged to <paramref name="writer"/>.</summary>
        public RecordingByteTransport(
            IByteTransport inner,
            CaptureLogWriter writer,
            Func<long>? clockMs = null,
            bool ownsInner = false,
            bool ownsWriter = false)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            _clockMs = clockMs ?? MonotonicClock.GetTimestampMs;
            _ownsInner = ownsInner;
            _ownsWriter = ownsWriter;
        }

        /// <inheritdoc />
        public bool IsOpen => _inner.IsOpen;

        /// <inheritdoc />
        public ValueTask OpenAsync(CancellationToken cancellationToken = default) =>
            _inner.OpenAsync(cancellationToken);

        /// <inheritdoc />
        public ValueTask CloseAsync(CancellationToken cancellationToken = default) =>
            _inner.CloseAsync(cancellationToken);

        /// <inheritdoc />
        public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            int read = await _inner.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                _writer.Write(_clockMs(), CaptureDirection.Rx, destination.Span.Slice(0, read));
            }
            return read;
        }

        /// <inheritdoc />
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (!source.IsEmpty)
            {
                _writer.Write(_clockMs(), CaptureDirection.Tx, source.Span);
            }
            await _inner.WriteAsync(source, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsWriter) _writer.Dispose();
            if (_ownsInner) _inner.Dispose();
        }

#if NET8_0_OR_GREATER
        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsWriter) _writer.Dispose();
            if (_ownsInner) await _inner.DisposeAsync().ConfigureAwait(false);
        }
#endif
    }
}

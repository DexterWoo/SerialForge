using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Time;
using SerialForge.Core.Transport;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Transparent decorator over an <see cref="IByteTransport"/> that records every transmitted and received byte chunk
    /// into a <see cref="CaptureLogWriter"/> on <c>net40</c>.
    /// </summary>
    public sealed class RecordingByteTransport : IByteTransport
    {
        private readonly IByteTransport _inner;
        private readonly CaptureLogWriter _log;
        private readonly Func<long> _clockMs;
        private readonly bool _ownsInner;
        private readonly bool _ownsLog;

        /// <summary>Initializes a new <see cref="RecordingByteTransport"/> wrapping <paramref name="inner"/>.</summary>
        public RecordingByteTransport(
            IByteTransport inner,
            CaptureLogWriter log,
            Func<long>? clockMs = null,
            bool ownsInner = true,
            bool ownsLog = false)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _clockMs = clockMs ?? MonotonicClock.GetTimestampMs;
            _ownsInner = ownsInner;
            _ownsLog = ownsLog;
        }

        /// <inheritdoc />
        public bool IsOpen => _inner.IsOpen;

        /// <inheritdoc />
        public void Open() => _inner.Open();

        /// <inheritdoc />
        public void Close() => _inner.Close();

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            int n = _inner.Read(buffer, offset, count, timeoutMs);
            if (n > 0)
            {
                _log.Write(_clockMs(), CaptureDirection.Rx, new ReadOnlyByteSlice(buffer, offset, n));
            }
            return n;
        }

        /// <inheritdoc />
        public void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);
            if (count > 0)
            {
                _log.Write(_clockMs(), CaptureDirection.Tx, new ReadOnlyByteSlice(buffer, offset, count));
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_ownsInner) _inner.Dispose();
            if (_ownsLog) _log.Dispose();
        }
    }
}

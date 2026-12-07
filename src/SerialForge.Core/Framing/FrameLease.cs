using System;
using System.Threading;
using SerialForge.Core.Buffers;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>
    /// Thread-safe, single-owner reference-class wrapper around a pooled buffer holding a decoded frame
    /// (and optional distinct raw wire bytes). Safe against struct value-copy double-return bugs.
    /// </summary>
    public sealed class FrameLease : IDisposable
    {
        private byte[]? _buffer;
        private readonly bool _fromPool;
        private readonly int _rawLength;
        private readonly int _frameOffset;
        private readonly int _frameLength;
        private int _disposed;

        private FrameLease(
            byte[] buffer,
            bool fromPool,
            int rawLength,
            int frameOffset,
            int frameLength,
            FrameAnomaly anomaly,
            byte anomalyDetail,
            int escapeCount)
        {
            _buffer = buffer;
            _fromPool = fromPool;
            _rawLength = rawLength;
            _frameOffset = frameOffset;
            _frameLength = frameLength;
            Anomaly = anomaly;
            AnomalyDetail = anomalyDetail;
            EscapeCount = escapeCount;
        }

        /// <summary>Gets the anomaly classification, or <see cref="FrameAnomaly.None"/> when valid.</summary>
        public FrameAnomaly Anomaly { get; }

        /// <summary>Gets an optional byte detail associated with the anomaly.</summary>
        public byte AnomalyDetail { get; }

        /// <summary>Gets the number of byte-stuffing escape sequences decoded in this frame.</summary>
        public int EscapeCount { get; }

        /// <summary>Gets whether the frame is valid.</summary>
        public bool IsValid => Anomaly == FrameAnomaly.None;

        /// <summary>Gets whether this lease has already been disposed.</summary>
        public bool IsDisposed => VolatileCompat.Read(ref _disposed) != 0;

        /// <summary>Gets the leased raw wire bytes.</summary>
        public ReadOnlyByteMemory RawWire
        {
            get
            {
                byte[] buf = GetAliveBuffer();
                return _rawLength == 0 ? ReadOnlyByteMemory.Empty : new ReadOnlyByteMemory(buf, 0, _rawLength);
            }
        }

        /// <summary>Gets the leased decoded frame bytes.</summary>
        public ReadOnlyByteMemory Frame
        {
            get
            {
                byte[] buf = GetAliveBuffer();
                return _frameLength == 0 ? ReadOnlyByteMemory.Empty : new ReadOnlyByteMemory(buf, _frameOffset, _frameLength);
            }
        }

        /// <summary>Gets a span view over <see cref="RawWire"/>.</summary>
        public ReadOnlyByteSpan RawWireSpan => RawWire.Span;

        /// <summary>Gets a span view over <see cref="Frame"/>.</summary>
        public ReadOnlyByteSpan FrameSpan => Frame.Span;

        /// <summary>Creates a sequential <see cref="FrameReader"/> over <see cref="FrameSpan"/>.</summary>
        public FrameReader CreateReader(Endianness endianness = Endianness.Little) =>
            new FrameReader(FrameSpan, endianness);

        /// <summary>Returns a zero-allocation <see cref="FrameView"/> backed by this lease.</summary>
        public FrameView AsView()
        {
            if (_frameOffset == 0 && _rawLength == _frameLength)
            {
                return new FrameView(FrameSpan, Anomaly, AnomalyDetail, EscapeCount);
            }
            return new FrameView(RawWireSpan, FrameSpan, Anomaly, AnomalyDetail, EscapeCount);
        }

        /// <summary>Copies <see cref="FrameSpan"/> into a new managed byte array.</summary>
        public byte[] ToFrameArray() => FrameSpan.ToArray();

        /// <summary>Copies <see cref="RawWireSpan"/> into a new managed byte array.</summary>
        public byte[] ToRawWireArray() => RawWireSpan.ToArray();

        /// <summary>Rents a pooled buffer and copies the contents of <paramref name="view"/> into a new <see cref="FrameLease"/>.</summary>
        public static FrameLease CreateFrom(in FrameView view)
        {
            var raw = view.RawWire;
            var frame = view.Frame;

            if (!view.HasDistinctRawWire)
            {
                if (frame.IsEmpty)
                {
                    return new FrameLease(
                        ArrayCompat.EmptyBytes,
                        fromPool: false,
                        rawLength: 0,
                        frameOffset: 0,
                        frameLength: 0,
                        view.Anomaly,
                        view.AnomalyDetail,
                        view.EscapeCount);
                }

                byte[] singleBuf = ArrayPool<byte>.Shared.Rent(frame.Length);
                frame.CopyTo(singleBuf);
                return new FrameLease(
                    singleBuf,
                    fromPool: true,
                    rawLength: frame.Length,
                    frameOffset: 0,
                    frameLength: frame.Length,
                    view.Anomaly,
                    view.AnomalyDetail,
                    view.EscapeCount);
            }

            int total = raw.Length + frame.Length;
            if (total == 0)
            {
                return new FrameLease(
                    ArrayCompat.EmptyBytes,
                    fromPool: false,
                    rawLength: 0,
                    frameOffset: 0,
                    frameLength: 0,
                    view.Anomaly,
                    view.AnomalyDetail,
                    view.EscapeCount);
            }

            byte[] buf = ArrayPool<byte>.Shared.Rent(total);
            raw.CopyTo(buf.AsSpan(0, raw.Length));
            frame.CopyTo(buf.AsSpan(raw.Length, frame.Length));
            return new FrameLease(
                buf,
                fromPool: true,
                rawLength: raw.Length,
                frameOffset: raw.Length,
                frameLength: frame.Length,
                view.Anomaly,
                view.AnomalyDetail,
                view.EscapeCount);
        }

        /// <summary>Thread-safely returns the rented buffer to the shared array pool at most once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            byte[]? buf = _buffer;
            _buffer = null;
            if (_fromPool && buf != null)
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        private byte[] GetAliveBuffer()
        {
            if (VolatileCompat.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(FrameLease));
            return _buffer ?? ArrayCompat.EmptyBytes;
        }
    }
}

using System;
using SerialForge.Core.Buffers;

namespace SerialForge.Core.Framing
{
    /// <summary>
    /// Zero-allocation view of a decoded or anomalous frame valid only for the duration of a callback.
    /// Call <see cref="ToLease"/> to promote ownership safely across async boundaries.
    /// </summary>
#if NET40
    public readonly struct FrameView
#else
    public readonly ref struct FrameView
#endif
    {
        private readonly ReadOnlyByteSpan _rawWire;
        private readonly ReadOnlyByteSpan _frame;
        private readonly bool _hasDistinctRawWire;

        /// <summary>Creates a <see cref="FrameView"/> where decoded frame bytes match the raw wire bytes.</summary>
        public FrameView(
            ReadOnlyByteSpan frame,
            FrameAnomaly anomaly = FrameAnomaly.None,
            byte anomalyDetail = 0,
            int escapeCount = 0)
        {
            _rawWire = frame;
            _frame = frame;
            _hasDistinctRawWire = false;
            Anomaly = anomaly;
            AnomalyDetail = anomalyDetail;
            EscapeCount = escapeCount;
        }

        /// <summary>Creates a <see cref="FrameView"/> with separate raw wire bytes and unescaped/decoded frame bytes.</summary>
        public FrameView(
            ReadOnlyByteSpan rawWire,
            ReadOnlyByteSpan frame,
            FrameAnomaly anomaly = FrameAnomaly.None,
            byte anomalyDetail = 0,
            int escapeCount = 0)
        {
            _rawWire = rawWire;
            _frame = frame;
            _hasDistinctRawWire = true;
            Anomaly = anomaly;
            AnomalyDetail = anomalyDetail;
            EscapeCount = escapeCount;
        }

        /// <summary>Gets the raw wire bytes captured before unescaping or delimiter stripping.</summary>
        public ReadOnlyByteSpan RawWire => _rawWire;

        /// <summary>Gets the decoded logical frame bytes.</summary>
        public ReadOnlyByteSpan Frame => _frame;

        /// <summary>Gets the anomaly classification, or <see cref="FrameAnomaly.None"/> when valid.</summary>
        public FrameAnomaly Anomaly { get; }

        /// <summary>Gets an optional byte detail associated with the anomaly (e.g. invalid escape token).</summary>
        public byte AnomalyDetail { get; }

        /// <summary>Gets the number of byte-stuffing escape sequences decoded in this frame.</summary>
        public int EscapeCount { get; }

        /// <summary>Gets whether the frame is valid (<see cref="Anomaly"/> equals <see cref="FrameAnomaly.None"/>).</summary>
        public bool IsValid => Anomaly == FrameAnomaly.None;

        /// <summary>Gets whether <see cref="RawWire"/> differs from <see cref="Frame"/>.</summary>
        public bool HasDistinctRawWire => _hasDistinctRawWire;

        /// <summary>Returns a copy of this view tagged with <paramref name="anomaly"/> and <paramref name="anomalyDetail"/>.</summary>
        public FrameView WithAnomaly(FrameAnomaly anomaly, byte anomalyDetail = 0) =>
            _hasDistinctRawWire
                ? new FrameView(_rawWire, _frame, anomaly, anomalyDetail, EscapeCount)
                : new FrameView(_frame, anomaly, anomalyDetail, EscapeCount);

        /// <summary>Creates a stack-only <see cref="FrameReader"/> cursor over <see cref="Frame"/>.</summary>
        public FrameReader CreateReader(Endianness endianness = Endianness.Little) =>
            new FrameReader(_frame, endianness);

        /// <summary>Copies <see cref="Frame"/> into a new managed byte array.</summary>
        public byte[] ToFrameArray() => _frame.ToArray();

        /// <summary>Copies <see cref="RawWire"/> into a new managed byte array.</summary>
        public byte[] ToRawWireArray() => _rawWire.ToArray();

        /// <summary>Promotes this stack view into a pooled heap-safe <see cref="FrameLease"/>.</summary>
        public FrameLease ToLease() => FrameLease.CreateFrom(in this);
    }
}

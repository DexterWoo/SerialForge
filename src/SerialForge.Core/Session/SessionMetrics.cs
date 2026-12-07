using System.Threading;

namespace SerialForge.Core.Session
{
    /// <summary>Thread-safe runtime counters exposed by <see cref="ProtocolSession.Metrics"/>.</summary>
    public sealed class SessionMetrics
    {
        private long _bytesSent;
        private long _bytesReceived;
        private long _framesDecoded;
        private long _anomaliesDetected;
        private long _unsolicitedFrames;
        private long _unsolicitedDropped;
        private long _requestsTimedOut;

        /// <summary>Gets total wire bytes written to the transport.</summary>
        public long BytesSent => Interlocked.Read(ref _bytesSent);

        /// <summary>Gets total wire bytes read from the transport.</summary>
        public long BytesReceived => Interlocked.Read(ref _bytesReceived);

        /// <summary>Gets total frames (valid and anomalous) emitted by the decoder.</summary>
        public long FramesDecoded => Interlocked.Read(ref _framesDecoded);

        /// <summary>Gets total anomalous frames emitted by the decoder.</summary>
        public long AnomaliesDetected => Interlocked.Read(ref _anomaliesDetected);

        /// <summary>Gets total valid frames not matched to a pending waiter.</summary>
        public long UnsolicitedFrames => Interlocked.Read(ref _unsolicitedFrames);

        /// <summary>Gets total unsolicited frames evicted due to a full unsolicited queue.</summary>
        public long UnsolicitedDropped => Interlocked.Read(ref _unsolicitedDropped);

        /// <summary>Gets total requests that terminated with <see cref="System.TimeoutException"/>.</summary>
        public long RequestsTimedOut => Interlocked.Read(ref _requestsTimedOut);

        internal void AddBytesSent(long count) => Interlocked.Add(ref _bytesSent, count);
        internal void AddBytesReceived(long count) => Interlocked.Add(ref _bytesReceived, count);
        internal void IncrementFramesDecoded() => Interlocked.Increment(ref _framesDecoded);
        internal void IncrementAnomalies() => Interlocked.Increment(ref _anomaliesDetected);
        internal void IncrementUnsolicited() => Interlocked.Increment(ref _unsolicitedFrames);
        internal void IncrementUnsolicitedDropped() => Interlocked.Increment(ref _unsolicitedDropped);
        internal void IncrementTimeouts() => Interlocked.Increment(ref _requestsTimedOut);
    }
}

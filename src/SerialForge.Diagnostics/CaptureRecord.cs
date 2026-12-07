namespace SerialForge.Diagnostics
{
    /// <summary>Represents a single timestamped wire capture entry from a JSONL capture log.</summary>
    public readonly struct CaptureRecord
    {
        /// <summary>Initializes a new capture record.</summary>
        public CaptureRecord(long timestampMs, CaptureDirection direction, byte[] rawBytes)
        {
            TimestampMs = timestampMs;
            Direction = direction;
            RawBytes = rawBytes;
        }

        /// <summary>Gets the monotonic capture timestamp in milliseconds.</summary>
        public long TimestampMs { get; }

        /// <summary>Gets the wire direction (<see cref="CaptureDirection.Rx"/> or <see cref="CaptureDirection.Tx"/>).</summary>
        public CaptureDirection Direction { get; }

        /// <summary>Gets the raw captured wire bytes.</summary>
        public byte[] RawBytes { get; }
    }
}

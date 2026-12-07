namespace SerialForge.Core.Framing
{
    /// <summary>Classifies framing, timeout, overflow, and integrity errors detected during RX decoding.</summary>
    public enum FrameAnomaly : byte
    {
        /// <summary>No anomaly; frame is valid.</summary>
        None = 0,
        /// <summary>A fresh start delimiter arrived while inside an unclosed frame.</summary>
        TruncatedBeforeNewStart = 1,
        /// <summary>An escape prefix was immediately followed by a frame delimiter or abort sequence.</summary>
        DanglingEscapeBeforeDelimiter = 2,
        /// <summary>An unmapped escape token followed the escape prefix.</summary>
        InvalidEscapeToken = 3,
        /// <summary>An incomplete partial frame timed out after <c>InterByteTimeoutMs</c>.</summary>
        PartialFrameTimeout = 4,
        /// <summary>Incoming bytes exceeded the decoder's configured maximum frame size.</summary>
        FrameOverflow = 5,
        /// <summary>Decoded frame length was below the configured minimum length.</summary>
        FrameTooShort = 6,
        /// <summary>Length-prefixed frame header declared a length outside <c>[MinFrameLength, MaxFrameLength]</c>.</summary>
        InvalidLength = 7,
        /// <summary>Frame checksum or CRC validation failed.</summary>
        ChecksumMismatch = 8,
        /// <summary>COBS-encoded frame contained malformed zero-run overhead bytes.</summary>
        InvalidCobsEncoding = 9,
        /// <summary>Expected fixed trailer bytes did not match at the end of the frame.</summary>
        InvalidTrailer = 10
    }
}

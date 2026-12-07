namespace SerialForge.Core.Buffers
{
    /// <summary>Specifies multi-byte integer and floating-point byte ordering.</summary>
    public enum Endianness : byte
    {
        /// <summary>Least-significant byte first.</summary>
        Little = 0,
        /// <summary>Most-significant byte first.</summary>
        Big = 1
    }
}

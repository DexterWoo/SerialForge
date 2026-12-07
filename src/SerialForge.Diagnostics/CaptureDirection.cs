namespace SerialForge.Diagnostics
{
    /// <summary>Indicates the wire direction of a captured chunk.</summary>
    public enum CaptureDirection : byte
    {
        /// <summary>Bytes received from the device.</summary>
        Rx = 0,
        /// <summary>Bytes transmitted to the device.</summary>
        Tx = 1
    }
}

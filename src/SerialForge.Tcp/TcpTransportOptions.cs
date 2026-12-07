using System;

namespace SerialForge.Tcp
{
    /// <summary>Configuration options for <see cref="TcpByteTransport"/>.</summary>
    public sealed class TcpTransportOptions
    {
        /// <summary>Target hostname or IP address.</summary>
        public string Host { get; set; } = "127.0.0.1";

        /// <summary>Target TCP port (1..65535).</summary>
        public int Port { get; set; }

        /// <summary>Disables Nagle's algorithm (<c>TCP_NODELAY</c>) for low-latency serial framing.</summary>
        public bool NoDelay { get; set; } = true;

        /// <summary>TCP connection establishment timeout in milliseconds.</summary>
        public int ConnectTimeoutMs { get; set; } = 5000;

        /// <summary>Enables socket-level TCP keep-alive probes.</summary>
        public bool KeepAlive { get; set; } = true;

        /// <summary>TCP keep-alive idle time in seconds on platforms that support <c>SocketOptionName.TcpKeepAliveTime</c>.</summary>
        public int KeepAliveTimeSeconds { get; set; } = 10;

        /// <summary>Socket receive buffer size in bytes.</summary>
        public int ReceiveBufferSize { get; set; } = 8192;

        /// <summary>Socket send buffer size in bytes.</summary>
        public int SendBufferSize { get; set; } = 8192;

        /// <summary>Validates option ranges and throws if invalid.</summary>
        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(Host))
                throw new ArgumentException("Host cannot be empty.", nameof(Host));
            if (Port < 1 || Port > 65535)
                throw new ArgumentOutOfRangeException(nameof(Port), "Port must be in range 1..65535.");
            if (ConnectTimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), "ConnectTimeoutMs must be positive.");
            if (ReceiveBufferSize < 64)
                throw new ArgumentOutOfRangeException(nameof(ReceiveBufferSize));
            if (SendBufferSize < 64)
                throw new ArgumentOutOfRangeException(nameof(SendBufferSize));
        }
    }
}

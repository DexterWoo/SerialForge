using System;
using System.IO.Ports;

namespace SerialForge.SerialPort
{
    /// <summary>Configuration options for <see cref="SerialPortTransport"/>.</summary>
    public sealed class SerialPortOptions
    {
        /// <summary>Serial baud rate (bits per second).</summary>
        public int BaudRate { get; set; } = 115200;

        /// <summary>Data bits per character (5..8).</summary>
        public int DataBits { get; set; } = 8;

        /// <summary>Parity checking mode.</summary>
        public Parity Parity { get; set; } = Parity.None;

        /// <summary>Stop bits setting.</summary>
        public StopBits StopBits { get; set; } = StopBits.One;

        /// <summary>Hardware/software flow control handshake mode.</summary>
        public Handshake Handshake { get; set; } = Handshake.None;

        /// <summary>Enables the Data Terminal Ready (DTR) signal. Defaults to <c>false</c> to avoid resetting MCUs on open.</summary>
        public bool DtrEnable { get; set; }

        /// <summary>Enables the Request to Send (RTS) signal.</summary>
        public bool RtsEnable { get; set; }

        /// <summary>OS serial input buffer size in bytes.</summary>
        public int ReadBufferSize { get; set; } = 4096;

        /// <summary>OS serial output buffer size in bytes.</summary>
        public int WriteBufferSize { get; set; } = 4096;

        /// <summary>Synchronous/async write timeout in milliseconds.</summary>
        public int WriteTimeoutMs { get; set; } = 1000;

        /// <summary>Discards stale OS RX/TX buffers immediately after opening the port.</summary>
        public bool DiscardBuffersOnOpen { get; set; } = true;

        /// <summary>When <c>true</c>, awaits <c>BaseStream.FlushAsync</c> after each write (disabled by default to avoid USB-UART driver stalls).</summary>
        public bool FlushOnWrite { get; set; }

        /// <summary>Validates option ranges and throws <see cref="ArgumentOutOfRangeException"/> on invalid settings.</summary>
        public void Validate()
        {
            if (BaudRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(BaudRate), "BaudRate must be positive.");
            if (DataBits < 5 || DataBits > 8)
                throw new ArgumentOutOfRangeException(nameof(DataBits), "DataBits must be between 5 and 8.");
            if (StopBits == StopBits.None)
                throw new ArgumentOutOfRangeException(nameof(StopBits), "StopBits.None is not supported by physical UARTs.");
            if (ReadBufferSize < 64)
                throw new ArgumentOutOfRangeException(nameof(ReadBufferSize), "ReadBufferSize must be at least 64.");
            if (WriteBufferSize < 64)
                throw new ArgumentOutOfRangeException(nameof(WriteBufferSize), "WriteBufferSize must be at least 64.");
            if (WriteTimeoutMs != System.IO.Ports.SerialPort.InfiniteTimeout && WriteTimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(WriteTimeoutMs), "WriteTimeoutMs must be positive or InfiniteTimeout.");
        }
    }
}

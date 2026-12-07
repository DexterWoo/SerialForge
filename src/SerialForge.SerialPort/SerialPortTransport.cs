using System;
using System.Buffers;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Transport;
using SysSerialPort = System.IO.Ports.SerialPort;

namespace SerialForge.SerialPort
{
    /// <summary>
    /// Async <see cref="IByteTransport"/> over <see cref="SysSerialPort.BaseStream"/>.
    /// Intentionally avoids <see cref="SysSerialPort.DataReceived"/> events and supports full flow-control/DTR/RTS configuration.
    /// </summary>
    public sealed class SerialPortTransport : IByteTransport
    {
        private readonly SysSerialPort _port;
        private readonly SerialPortOptions _options;
        private bool _disposed;

        /// <summary>Initializes a new <see cref="SerialPortTransport"/> for <paramref name="portName"/>.</summary>
        public SerialPortTransport(string portName, SerialPortOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(portName))
                throw new ArgumentException("Port name cannot be empty.", nameof(portName));

            _options = options ?? new SerialPortOptions();
            _options.Validate();

            _port = new SysSerialPort(
                portName,
                _options.BaudRate,
                _options.Parity,
                _options.DataBits,
                _options.StopBits)
            {
                Handshake = _options.Handshake,
                DtrEnable = _options.DtrEnable,
                RtsEnable = _options.RtsEnable,
                ReadBufferSize = _options.ReadBufferSize,
                WriteBufferSize = _options.WriteBufferSize,
                ReadTimeout = SysSerialPort.InfiniteTimeout,
                WriteTimeout = _options.WriteTimeoutMs
            };
        }

        /// <summary>Gets the configured OS serial port name.</summary>
        public string PortName => _port.PortName;

        /// <summary>Gets the port configuration options.</summary>
        public SerialPortOptions Options => _options;

        /// <inheritdoc />
        public bool IsOpen => !_disposed && _port.IsOpen;

        /// <summary>Lists serial port names available on the local machine.</summary>
        public static string[] GetPortNames() => SysSerialPort.GetPortNames();

        /// <inheritdoc />
        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SerialPortTransport));
            cancellationToken.ThrowIfCancellationRequested();

            if (!_port.IsOpen)
            {
                _port.Open();
                if (_options.DiscardBuffersOnOpen)
                {
                    _port.DiscardInBuffer();
                    _port.DiscardOutBuffer();
                }
            }

            return default;
        }

        /// <inheritdoc />
        public ValueTask CloseAsync(CancellationToken cancellationToken = default)
        {
            if (!_disposed && _port.IsOpen)
            {
                _port.Close();
            }
            return default;
        }

        /// <inheritdoc />
        public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SerialPortTransport));
            if (!_port.IsOpen) return new ValueTask<int>(0);

#if NET8_0_OR_GREATER
            return _port.BaseStream.ReadAsync(destination, cancellationToken);
#else
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)destination, out ArraySegment<byte> segment) &&
                segment.Array != null)
            {
                return new ValueTask<int>(_port.BaseStream.ReadAsync(segment.Array, segment.Offset, segment.Count, cancellationToken));
            }
            return ReadPooledAsync(destination, cancellationToken);
#endif
        }

        /// <inheritdoc />
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SerialPortTransport));
            if (!_port.IsOpen) throw new InvalidOperationException("Serial port is not open.");

#if NET8_0_OR_GREATER
            await _port.BaseStream.WriteAsync(source, cancellationToken).ConfigureAwait(false);
#else
            if (MemoryMarshal.TryGetArray(source, out ArraySegment<byte> segment) && segment.Array != null)
            {
                await _port.BaseStream.WriteAsync(segment.Array, segment.Offset, segment.Count, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(source.Length);
                try
                {
                    source.CopyTo(rented);
                    await _port.BaseStream.WriteAsync(rented, 0, source.Length, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
#endif
            if (_options.FlushOnWrite)
            {
                await _port.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

#if !NET8_0_OR_GREATER
        private async ValueTask<int> ReadPooledAsync(Memory<byte> destination, CancellationToken cancellationToken)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(destination.Length);
            try
            {
                int read = await _port.BaseStream.ReadAsync(rented, 0, destination.Length, cancellationToken).ConfigureAwait(false);
                if (read > 0)
                {
                    rented.AsSpan(0, read).CopyTo(destination.Span);
                }
                return read;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
#endif

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _port.Dispose();
        }

#if NET8_0_OR_GREATER
        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
#endif
    }
}

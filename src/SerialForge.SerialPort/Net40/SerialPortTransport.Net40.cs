using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using SerialForge.Core.Transport;

namespace SerialForge.SerialPort
{
    /// <summary>
    /// Windows XP / <c>net40</c> <see cref="IByteTransport"/> over <see cref="System.IO.Ports.SerialPort"/>.
    /// Uses an event-signaled pull loop (<c>DataReceived</c> only signals an <see cref="AutoResetEvent"/>;
    /// bytes are drained exclusively by the single consumer calling <see cref="Read"/>),
    /// avoiding both <c>DataReceived</c> thread-pool races and legacy XP <c>BaseStream.BeginRead</c> driver stalls.
    /// </summary>
    public sealed class SerialPortTransport : IByteTransport
    {
        private readonly string _portName;
        private readonly SerialPortOptions _options;
        private readonly AutoResetEvent _dataSignal = new AutoResetEvent(false);
        private System.IO.Ports.SerialPort? _port;
        private int _disposed;

        /// <summary>Initializes a new <see cref="SerialPortTransport"/> for <paramref name="portName"/>.</summary>
        public SerialPortTransport(string portName, SerialPortOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(portName))
                throw new ArgumentException("Port name cannot be empty.", nameof(portName));

            _portName = portName;
            _options = options ?? new SerialPortOptions();
            _options.Validate();
        }

        /// <summary>Gets the configured serial port name (e.g. <c>COM3</c>).</summary>
        public string PortName => _portName;

        /// <summary>Gets the configured serial port options.</summary>
        public SerialPortOptions Options => _options;

        /// <inheritdoc />
        public bool IsOpen => _port != null && _port.IsOpen && Interlocked.CompareExchange(ref _disposed, 0, 0) == 0;

        /// <summary>Returns the list of available serial port names on the local machine.</summary>
        public static string[] GetPortNames() => System.IO.Ports.SerialPort.GetPortNames();

        /// <inheritdoc />
        public void Open()
        {
            ThrowIfDisposed();
            if (_port != null && _port.IsOpen) return;

            var port = new System.IO.Ports.SerialPort(_portName, _options.BaudRate, _options.Parity, _options.DataBits, _options.StopBits)
            {
                Handshake = _options.Handshake,
                DtrEnable = _options.DtrEnable,
                RtsEnable = _options.RtsEnable,
                ReadBufferSize = _options.ReadBufferSize,
                WriteBufferSize = _options.WriteBufferSize,
                WriteTimeout = _options.WriteTimeoutMs,
                ReadTimeout = 500
            };

            port.DataReceived += OnDataReceived;
            try
            {
                port.Open();
                if (_options.DiscardBuffersOnOpen)
                {
                    try { port.DiscardInBuffer(); } catch { }
                    try { port.DiscardOutBuffer(); } catch { }
                }
            }
            catch
            {
                port.DataReceived -= OnDataReceived;
                port.Dispose();
                throw;
            }

            _port = port;
        }

        /// <inheritdoc />
        public void Close()
        {
            var port = _port;
            if (port != null)
            {
                port.DataReceived -= OnDataReceived;
                try
                {
                    if (port.IsOpen)
                    {
                        port.Close();
                    }
                }
                catch
                {
                }
            }

            SafeSetSignal();
        }

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            ThrowIfDisposed();
            var port = _port;
            if (port == null || !port.IsOpen)
                return -1;
            if (count <= 0)
                return 0;

            try
            {
                int available = port.BytesToRead;
                if (available <= 0)
                {
                    int waitMs = timeoutMs <= 0 ? 1 : timeoutMs;
                    try
                    {
                        _dataSignal.WaitOne(waitMs);
                    }
                    catch (ObjectDisposedException)
                    {
                        return -1;
                    }

                    if (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0 || !port.IsOpen)
                        return -1;

                    available = port.BytesToRead;
                    if (available <= 0)
                        return 0;
                }

                int toRead = Math.Min(count, available);
                return port.Read(buffer, offset, toRead);
            }
            catch (TimeoutException)
            {
                return 0;
            }
            catch (InvalidOperationException) when (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0 || !port.IsOpen)
            {
                return -1;
            }
            catch (IOException) when (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0 || !port.IsOpen)
            {
                return -1;
            }
            catch (ObjectDisposedException)
            {
                return -1;
            }
        }

        /// <inheritdoc />
        public void Write(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            var port = _port;
            if (port == null || !port.IsOpen)
                throw new TransportDisconnectedException($"Serial port '{_portName}' is not open.");

            port.Write(buffer, offset, count);
            if (_options.FlushOnWrite)
            {
                port.BaseStream.Flush();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            var port = Interlocked.Exchange(ref _port, null);
            if (port != null)
            {
                port.DataReceived -= OnDataReceived;
                try { port.Dispose(); } catch { }
            }

            SafeSetSignal();
            try { _dataSignal.Close(); } catch { }
        }

        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            SafeSetSignal();
        }

        private void SafeSetSignal()
        {
            try
            {
                _dataSignal.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void ThrowIfDisposed()
        {
            if (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0)
                throw new ObjectDisposedException(nameof(SerialPortTransport));
        }
    }
}

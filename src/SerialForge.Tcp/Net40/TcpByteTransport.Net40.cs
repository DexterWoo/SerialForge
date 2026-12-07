using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using SerialForge.Core.Transport;

namespace SerialForge.Tcp
{
    /// <summary>
    /// Zero-dependency TCP client byte transport for <c>net40</c> (RS232/RS485 Ethernet gateways and serial servers).
    /// </summary>
    public sealed class TcpByteTransport : IByteTransport
    {
        private readonly TcpTransportOptions _options;
        private TcpClient? _client;
        private NetworkStream? _stream;
        private int _disposed;

        /// <summary>Initializes a new <see cref="TcpByteTransport"/> targeting <paramref name="host"/> and <paramref name="port"/>.</summary>
        public TcpByteTransport(string host, int port)
            : this(new TcpTransportOptions { Host = host, Port = port })
        {
        }

        /// <summary>Initializes a new <see cref="TcpByteTransport"/> with explicit <paramref name="options"/>.</summary>
        public TcpByteTransport(TcpTransportOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _options.Validate();
        }

        /// <summary>Gets the configured TCP transport options.</summary>
        public TcpTransportOptions Options => _options;

        /// <inheritdoc />
        public bool IsOpen => _client != null && _client.Connected && _stream != null && Interlocked.CompareExchange(ref _disposed, 0, 0) == 0;

        /// <inheritdoc />
        public void Open()
        {
            ThrowIfDisposed();
            if (IsOpen) return;

            var client = new TcpClient
            {
                NoDelay = _options.NoDelay,
                ReceiveBufferSize = _options.ReceiveBufferSize,
                SendBufferSize = _options.SendBufferSize
            };

            try
            {
                if (_options.KeepAlive)
                {
                    client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                }

                IAsyncResult ar = client.BeginConnect(_options.Host, _options.Port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(_options.ConnectTimeoutMs))
                {
                    try { client.Close(); } catch { }
                    throw new TimeoutException($"TCP connect to {_options.Host}:{_options.Port} timed out after {_options.ConnectTimeoutMs} ms.");
                }

                client.EndConnect(ar);
                _stream = client.GetStream();
                _client = client;
            }
            catch
            {
                try { client.Close(); } catch { }
                throw;
            }
        }

        /// <inheritdoc />
        public void Close()
        {
            var stream = Interlocked.Exchange(ref _stream, null);
            var client = Interlocked.Exchange(ref _client, null);
            try { stream?.Close(); } catch { }
            try { client?.Close(); } catch { }
        }

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            ThrowIfDisposed();
            var stream = _stream;
            if (stream == null) return -1;
            if (count <= 0) return 0;

            try
            {
                int waitMs = timeoutMs <= 0 ? 1 : timeoutMs;
                if (stream.ReadTimeout != waitMs)
                {
                    stream.ReadTimeout = waitMs;
                }

                int n = stream.Read(buffer, offset, count);
                return n == 0 ? -1 : n;
            }
            catch (IOException ioEx) when (ioEx.InnerException is SocketException sockEx && sockEx.SocketErrorCode == SocketError.TimedOut)
            {
                return 0;
            }
            catch (IOException) when (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0)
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
            var stream = _stream;
            if (stream == null)
                throw new TransportDisconnectedException($"TCP connection to {_options.Host}:{_options.Port} is not open.");

            stream.Write(buffer, offset, count);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            Close();
        }

        private void ThrowIfDisposed()
        {
            if (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0)
                throw new ObjectDisposedException(nameof(TcpByteTransport));
        }
    }
}

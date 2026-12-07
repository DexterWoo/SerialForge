using System;
using System.Buffers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Transport;

namespace SerialForge.Tcp
{
    /// <summary>
    /// Zero-dependency <see cref="IByteTransport"/> over TCP (<see cref="TcpClient"/> / <see cref="NetworkStream"/>)
    /// for RS232/RS485-to-Ethernet serial servers and device gateways.
    /// </summary>
    public sealed class TcpByteTransport : IByteTransport
    {
        private readonly TcpTransportOptions _options;
        private TcpClient? _client;
        private NetworkStream? _stream;
        private bool _disposed;

        /// <summary>Initializes a new TCP transport for <paramref name="host"/> and <paramref name="port"/>.</summary>
        public TcpByteTransport(string host, int port, TcpTransportOptions? options = null)
        {
            _options = options ?? new TcpTransportOptions();
            _options.Host = host;
            _options.Port = port;
            _options.Validate();
        }

        /// <summary>Initializes a new TCP transport using <paramref name="options"/>.</summary>
        public TcpByteTransport(TcpTransportOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _options.Validate();
        }

        /// <summary>Gets the TCP transport options.</summary>
        public TcpTransportOptions Options => _options;

        /// <inheritdoc />
        public bool IsOpen => !_disposed && _client != null && _client.Connected && _stream != null;

        /// <inheritdoc />
        public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TcpByteTransport));
            if (IsOpen) return;

            var client = new TcpClient
            {
                NoDelay = _options.NoDelay,
                ReceiveBufferSize = _options.ReceiveBufferSize,
                SendBufferSize = _options.SendBufferSize
            };

            try
            {
                ConfigureKeepAlive(client.Client);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_options.ConnectTimeoutMs);

#if NET8_0_OR_GREATER
                await client.ConnectAsync(_options.Host, _options.Port, timeoutCts.Token).ConfigureAwait(false);
#else
                Task connectTask = client.ConnectAsync(_options.Host, _options.Port);
                var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (timeoutCts.Token.Register(static s => ((TaskCompletionSource<bool>)s!).TrySetResult(true), cancelTcs))
                {
                    Task winner = await Task.WhenAny(connectTask, cancelTcs.Task).ConfigureAwait(false);
                    if (!ReferenceEquals(winner, connectTask))
                    {
                        client.Dispose();
                        timeoutCts.Token.ThrowIfCancellationRequested();
                    }
                    await connectTask.ConfigureAwait(false);
                }
#endif
                _client = client;
                _stream = client.GetStream();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                client.Dispose();
                throw new TimeoutException($"TCP connect to {_options.Host}:{_options.Port} timed out after {_options.ConnectTimeoutMs} ms.");
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        /// <inheritdoc />
        public ValueTask CloseAsync(CancellationToken cancellationToken = default)
        {
            CloseCore();
            return default;
        }

        /// <inheritdoc />
        public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TcpByteTransport));
            NetworkStream? stream = _stream;
            if (stream == null) return new ValueTask<int>(0);

#if NET8_0_OR_GREATER
            return stream.ReadAsync(destination, cancellationToken);
#else
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)destination, out ArraySegment<byte> segment) &&
                segment.Array != null)
            {
                return new ValueTask<int>(stream.ReadAsync(segment.Array, segment.Offset, segment.Count, cancellationToken));
            }
            return ReadPooledAsync(stream, destination, cancellationToken);
#endif
        }

        /// <inheritdoc />
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TcpByteTransport));
            NetworkStream? stream = _stream;
            if (stream == null) throw new InvalidOperationException("TCP transport is not open.");

#if NET8_0_OR_GREATER
            await stream.WriteAsync(source, cancellationToken).ConfigureAwait(false);
#else
            if (MemoryMarshal.TryGetArray(source, out ArraySegment<byte> segment) && segment.Array != null)
            {
                await stream.WriteAsync(segment.Array, segment.Offset, segment.Count, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(source.Length);
                try
                {
                    source.CopyTo(rented);
                    await stream.WriteAsync(rented, 0, source.Length, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
#endif
        }

#if !NET8_0_OR_GREATER
        private static async ValueTask<int> ReadPooledAsync(NetworkStream stream, Memory<byte> destination, CancellationToken cancellationToken)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(destination.Length);
            try
            {
                int read = await stream.ReadAsync(rented, 0, destination.Length, cancellationToken).ConfigureAwait(false);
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

        private void ConfigureKeepAlive(Socket socket)
        {
            if (!_options.KeepAlive) return;
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
#if NET8_0_OR_GREATER
                if (_options.KeepAliveTimeSeconds > 0)
                {
                    socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, _options.KeepAliveTimeSeconds);
                }
#endif
            }
            catch (SocketException)
            {
                // Some platforms or sockets do not support optional keep-alive tuning.
            }
            catch (PlatformNotSupportedException)
            {
            }
        }

        private void CloseCore()
        {
            _stream?.Dispose();
            _stream = null;
            _client?.Dispose();
            _client = null;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CloseCore();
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

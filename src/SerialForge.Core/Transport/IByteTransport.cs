using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SerialForge.Core.Transport
{
    /// <summary>Thrown when an underlying byte transport closes or faults while requests or reads are active.</summary>
    public sealed class TransportDisconnectedException : IOException
    {
        /// <summary>Initializes a new <see cref="TransportDisconnectedException"/> with a message.</summary>
        public TransportDisconnectedException(string message)
            : base(message)
        {
        }

        /// <summary>Initializes a new <see cref="TransportDisconnectedException"/> with a message and inner exception.</summary>
        public TransportDisconnectedException(string message, Exception? innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>Pull-based asynchronous byte stream transport abstraction.</summary>
    public interface IByteTransport : IDisposable
#if NET8_0_OR_GREATER
        , IAsyncDisposable
#endif
    {
        /// <summary>Gets whether the transport is currently open and ready for I/O.</summary>
        bool IsOpen { get; }

        /// <summary>Opens the underlying transport connection.</summary>
        ValueTask OpenAsync(CancellationToken cancellationToken = default);

        /// <summary>Closes the underlying transport connection.</summary>
        ValueTask CloseAsync(CancellationToken cancellationToken = default);

        /// <summary>Reads bytes into <paramref name="destination"/> and returns the byte count read (0 indicates EOF).</summary>
        ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default);

        /// <summary>Writes all bytes in <paramref name="source"/> to the underlying transport.</summary>
        ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default);
    }
}

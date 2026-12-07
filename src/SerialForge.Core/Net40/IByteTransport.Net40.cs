using System;
using System.IO;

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

    /// <summary>
    /// Pull-based blocking byte stream transport abstraction for <c>net40</c> (Windows XP / legacy .NET Framework).
    /// </summary>
    public interface IByteTransport : IDisposable
    {
        /// <summary>Gets whether the transport is currently open and ready for I/O.</summary>
        bool IsOpen { get; }

        /// <summary>Opens the underlying transport connection.</summary>
        void Open();

        /// <summary>Closes the underlying transport connection.</summary>
        void Close();

        /// <summary>
        /// Reads available bytes into <paramref name="buffer"/> starting at <paramref name="offset"/>,
        /// waiting up to <paramref name="timeoutMs"/> milliseconds for data.
        /// Returns <c>&gt; 0</c> for bytes read, <c>0</c> if the wait timed out without new bytes,
        /// or <c>-1</c> if the transport reached end-of-stream / closed gracefully.
        /// </summary>
        int Read(byte[] buffer, int offset, int count, int timeoutMs);

        /// <summary>Writes <paramref name="count"/> bytes from <paramref name="buffer"/> starting at <paramref name="offset"/>.</summary>
        void Write(byte[] buffer, int offset, int count);
    }
}

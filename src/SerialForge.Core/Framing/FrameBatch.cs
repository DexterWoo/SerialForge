using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>
    /// Single-owner disposable collection of <see cref="FrameLease"/> instances returned by multi-frame
    /// 1-to-N exchanges (such as AT multi-line replies, ACK+Result flows, or paginated dumps).
    /// Disposing the batch deterministically returns every leased buffer to the shared pool.
    /// </summary>
    public sealed class FrameBatch : IDisposable, IEnumerable<FrameLease>
    {
        private FrameLease[]? _frames;
        private int _disposed;

        internal FrameBatch(FrameLease[] frames)
        {
            _frames = frames ?? throw new ArgumentNullException(nameof(frames));
        }

        /// <summary>Gets the number of frames captured in this batch.</summary>
        public int Count => GetAliveFrames().Length;

        /// <summary>Gets whether this batch has already been disposed.</summary>
        public bool IsDisposed => VolatileCompat.Read(ref _disposed) != 0;

        /// <summary>Gets the <see cref="FrameLease"/> at <paramref name="index"/>.</summary>
        public FrameLease this[int index] => GetAliveFrames()[index];

        /// <summary>Returns an enumerator over the captured <see cref="FrameLease"/> instances.</summary>
        public IEnumerator<FrameLease> GetEnumerator()
        {
            FrameLease[] frames = GetAliveFrames();
            for (int i = 0; i < frames.Length; i++)
            {
                yield return frames[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Disposes every <see cref="FrameLease"/> in this batch at most once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            FrameLease[]? frames = Interlocked.Exchange(ref _frames, null);
            if (frames != null)
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    frames[i]?.Dispose();
                }
            }
        }

        private FrameLease[] GetAliveFrames()
        {
            if (VolatileCompat.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(FrameBatch));
            return _frames ?? new FrameLease[0];
        }
    }
}

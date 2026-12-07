using System;
using System.Threading.Tasks;
using SerialForge.Core.Framing;
using Xunit;

namespace SerialForge.Tests
{
    public class FrameLeaseOwnershipTests
    {
        [Fact]
        public void FrameLease_IdempotentDoubleAndConcurrentDispose_ThrowsAfterDisposal()
        {
            byte[] raw = { 0xF0, 0x01, 0xFA };
            byte[] inner = { 0x01 };
            var view = new FrameView(raw, inner, escapeCount: 1);
            var lease = view.ToLease();

            Assert.Equal(raw, lease.RawWireSpan.ToArray());
            Assert.Equal(inner, lease.FrameSpan.ToArray());
            Assert.Equal(1, lease.EscapeCount);

            Parallel.For(0, 16, _ => lease.Dispose());
            lease.Dispose();

            Assert.True(lease.IsDisposed);
            Assert.Throws<ObjectDisposedException>(() => _ = lease.Frame);
            Assert.Throws<ObjectDisposedException>(() => _ = lease.RawWire);
            Assert.Throws<ObjectDisposedException>(() => _ = lease.FrameSpan.Length);
        }

        [Fact]
        public void FrameLease_SameRawAndFrame_SharesSingleUnderlyingSegment()
        {
            byte[] payload = { 0xAA, 0x55, 0x04, 0x01 };
            var view = new FrameView(payload);
            Assert.False(view.HasDistinctRawWire);

            using FrameLease lease = view.ToLease();
            Assert.Equal(payload, lease.FrameSpan.ToArray());
            Assert.Equal(payload, lease.RawWireSpan.ToArray());
        }
    }
}

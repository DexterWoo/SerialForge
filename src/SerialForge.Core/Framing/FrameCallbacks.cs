using System;

namespace SerialForge.Core.Framing
{
    /// <summary>Invoked synchronously by a decoder or session with a zero-allocation <see cref="FrameView"/>.</summary>
    public delegate void FrameCallback(in FrameView frame);

    /// <summary>Synchronously decodes a <see cref="FrameView"/> into a typed response value.</summary>
    public delegate TResponse FrameViewDecoder<out TResponse>(in FrameView frame);

    /// <summary>Encodes custom TX wire bytes directly into a caller-supplied destination span.</summary>
    public delegate void CustomFrameEncoder<TState>(in TState state, ByteSpan destination);

    /// <summary>Evaluates whether a decoded <see cref="FrameView"/> satisfies a per-request matching or termination rule.</summary>
    public delegate bool FramePredicate(in FrameView frame);
}

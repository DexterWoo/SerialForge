namespace SerialForge.Core.Session
{
    /// <summary>
    /// Request descriptor produced per poll iteration by a <see cref="TriggerStep"/> factory.
    /// Works identically across <c>net8.0</c>, <c>netstandard2.0</c>, <c>net462</c>, and <c>net40</c>.
    /// </summary>
    public readonly struct StatusPollRequest
    {
        /// <summary>Initializes a new <see cref="StatusPollRequest"/>.</summary>
        public StatusPollRequest(ReadOnlyByteMemory payload, FrameMatchKey matchKey)
        {
            Payload = payload;
            MatchKey = matchKey;
        }

        /// <summary>Gets the request payload to transmit for this poll.</summary>
        public ReadOnlyByteMemory Payload { get; }

        /// <summary>Gets the correlation key expected on the status reply.</summary>
        public FrameMatchKey MatchKey { get; }
    }
}

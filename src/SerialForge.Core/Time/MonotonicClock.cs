using System.Diagnostics;

namespace SerialForge.Core.Time
{
    /// <summary>
    /// Overflow-safe monotonic millisecond clock backed by <see cref="Stopwatch"/>.
    /// Avoids the 106-day <c>Int64</c> multiplication overflow on 1 GHz Linux clocks.
    /// </summary>
    public static class MonotonicClock
    {
        private static readonly long s_startTimestamp = Stopwatch.GetTimestamp();
        private static readonly long s_frequency = Stopwatch.Frequency > 0 ? Stopwatch.Frequency : 1;

        /// <summary>Returns elapsed monotonic milliseconds since process start of <see cref="MonotonicClock"/>.</summary>
        public static long GetTimestampMs()
        {
            long delta = Stopwatch.GetTimestamp() - s_startTimestamp;
            if (delta <= 0) return 0;

            long seconds = delta / s_frequency;
            long remainder = delta % s_frequency;
            return (seconds * 1000L) + ((remainder * 1000L) / s_frequency);
        }
    }
}

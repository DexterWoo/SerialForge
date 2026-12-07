using System.Threading;

namespace SerialForge.Core.Compat
{
    internal static class VolatileCompat
    {
        public static int Read(ref int location)
        {
#if NET40
            return Interlocked.CompareExchange(ref location, 0, 0);
#else
            return Volatile.Read(ref location);
#endif
        }

        public static void Write(ref int location, int value)
        {
#if NET40
            Interlocked.Exchange(ref location, value);
#else
            Volatile.Write(ref location, value);
#endif
        }

        public static long Read(ref long location)
        {
#if NET40
            return Interlocked.Read(ref location);
#else
            return Volatile.Read(ref location);
#endif
        }

        public static void Write(ref long location, long value)
        {
#if NET40
            Interlocked.Exchange(ref location, value);
#else
            Volatile.Write(ref location, value);
#endif
        }
    }
}

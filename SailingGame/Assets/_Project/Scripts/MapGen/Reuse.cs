using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// #379: the big arrays of one window of the world serve the next one. Made anew and thrown away they were some hundreds of MB a
    /// window, and collecting that stopped the game. An array comes back all zeros, as a new one. Any thread.
    /// Give back only what nobody reads any more; one not given back is ordinary garbage.
    /// </summary>
    public static class Reuse
    {
        const int Least = 64 * 1024;   // bytes; a smaller one is simply made
        /// <summary>Bytes kept at most (GarbagePace sets it by the machine's memory).</summary>
        public static long Most = 256L << 20;

        static readonly LinkedList<(Array a, long bytes)> free = new LinkedList<(Array, long)>();   // the last given are last
        static long held, served, made;

        public static T[] Take<T>(int n) where T : unmanaged => (T[])Find(typeof(T[]), n, 0, 0) ?? Made(new T[n], Size<T>(n));

        public static T[,] Take<T>(int a, int b) where T : unmanaged => (T[,])Find(typeof(T[,]), a, b, 0) ?? Made(new T[a, b], Size<T>((long)a * b));

        public static T[,,] Take<T>(int a, int b, int c) where T : unmanaged => (T[,,])Find(typeof(T[,,]), a, b, c) ?? Made(new T[a, b, c], Size<T>((long)a * b * c));

        public static void Give<T>(ref T[] a) where T : unmanaged { if (a != null) Put(a, Size<T>(a.Length)); a = null; }
        public static void Give<T>(ref T[,] a) where T : unmanaged { if (a != null) Put(a, Size<T>(a.Length)); a = null; }
        public static void Give<T>(ref T[,,] a) where T : unmanaged { if (a != null) Put(a, Size<T>(a.Length)); a = null; }

        static unsafe long Size<T>(long n) where T : unmanaged => n * sizeof(T);

        static T Made<T>(T a, long bytes) where T : class
        {
            if (bytes >= Least) lock (free) made += bytes;
            return a;
        }

        static Array Find(Type type, int x, int y, int z)
        {
            Array got = null;
            lock (free)
                for (var at = free.Last; at != null; at = at.Previous)
                {
                    var a = at.Value.a;
                    if (a.GetType() != type || a.GetLength(0) != x || a.Rank > 1 && a.GetLength(1) != y || a.Rank > 2 && a.GetLength(2) != z) continue;
                    free.Remove(at);
                    held -= at.Value.bytes; served += at.Value.bytes;
                    got = a;
                    break;
                }
            if (got != null) Array.Clear(got, 0, got.Length);
            return got;
        }

        static void Put(Array a, long bytes)
        {
            if (bytes < Least || bytes > Most) return;
            lock (free)
            {
                foreach (var f in free) if (ReferenceEquals(f.a, a)) throw new InvalidOperationException("an array given back twice");
                free.AddLast((a, bytes));
                held += bytes;
                while (held > Most) { held -= free.First.Value.bytes; free.RemoveFirst(); }
            }
        }

        /// <summary>For the log: what was served again, made anew and is held, MB; the first two since the last call.</summary>
        public static string Report()
        {
            lock (free)
            {
                string s = FormattableString.Invariant($"{served >> 20} MB of arrays used again, {made >> 20} made, {held >> 20} held");
                served = made = 0;
                return s;
            }
        }

        /// <summary>The arrays of one piece of work, all given back at its end: <c>using var own = new Reuse.Lot();</c></summary>
        public sealed class Lot : IDisposable
        {
            readonly List<(Array a, long bytes)> mine = new List<(Array, long)>();

            public T[] Of<T>(int n) where T : unmanaged
            {
                var a = Take<T>(n);
                lock (mine) mine.Add((a, Size<T>(n)));
                return a;
            }

            public void Dispose()
            {
                foreach (var m in mine) Put(m.a, m.bytes);
                mine.Clear();
            }
        }
    }
}

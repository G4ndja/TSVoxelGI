using System;
using Unity.Collections;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>Matches ActiveProbe in TSVoxelGIDDGI.compute.</summary>
    internal struct ActiveProbe
    {
        public uint Index;
        public float History;
        public uint Rotation;
        public uint Unused;     // keeps the 16-byte stride of the shader
    }

    /// <summary>
    /// Chooses the probes to trace each frame. The screen reports which probes it uses. Those come
    /// first, wherever the camera pivot is. The rest of the budget keeps probes near geometry ready
    /// for the next camera move. Probes in empty air are never traced.
    /// It never touches the board, so tests run the same code.
    /// </summary>
    internal sealed class ProbeScheduler
    {
        public const int MaxProbes = 64 * 22 * 64;
        public const int MaskWords = MaxProbes / 32;
        public const int MaxBatch = 1024;
        public const int Rotations = 1024;

        private const int SettledVisits = 24;
        private const double SettledInterval = 0.10;    // a settled probe gains nothing from more
        private const double BackgroundInterval = 1.0; // the same for a probe off screen

        private readonly uint[] _visibleNow = new uint[MaskWords];
        private readonly uint[] _visible = new uint[MaskWords];
        private readonly uint[] _useful = new uint[MaskWords];
        private readonly uint[] _waiting = new uint[MaskWords];
        private readonly double[] _traced = new double[MaxProbes];
        private readonly uint[] _stamp = new uint[MaxProbes];
        private readonly ushort[] _turns = new ushort[MaxProbes];
        private readonly byte[] _visits = new byte[MaxProbes];
        private readonly int[] _order = new int[MaskWords];

        private int _count, _words;
        private int _newVisibleCursor, _visibleCursor, _newUsefulCursor, _usefulCursor;
        private uint _frame;
        private int _filled;

        public int VisibleCount { get; private set; }
        public int UsefulCount { get; private set; }

        public void Configure(int probeCount)
        {
            _count = probeCount;
            _words = (probeCount + 31) / 32;
            // Neighbouring words are visited far apart in time, so an update never sweeps over the screen.
            int stride = Mathf.Max(1, (int)(_words * 0.618f));
            while (Gcd(stride, _words) != 1) stride++;
            for (int i = 0, w = 0; i < _words; ++i, w = (w + stride) % _words) _order[i] = w;
            Reset();
        }

        private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

        /// <summary>All probes lost their light.</summary>
        public void Reset()
        {
            Array.Clear(_visibleNow, 0, MaskWords);
            Array.Clear(_visible, 0, MaskWords);
            Array.Clear(_useful, 0, MaskWords);
            Array.Clear(_waiting, 0, MaskWords);
            Array.Clear(_visits, 0, MaxProbes);
            Array.Clear(_traced, 0, MaxProbes);
            VisibleCount = UsefulCount = 0;
        }

        /// <summary>The slot now belongs to another place, or light around it changed.</summary>
        public void Forget(int probe, int keepVisits = 0)
        {
            if (_visits[probe] > keepVisits) _visits[probe] = (byte)keepVisits;
        }

        /// <summary>Sun, sky or a setting changed. Every probe follows quickly on its next visits.</summary>
        public void ForgetAll(int keepVisits)
        {
            for (int i = 0; i < _count; ++i)
                if (_visits[i] > keepVisits) _visits[i] = (byte)keepVisits;
        }

        /// <summary>Probes the last few frames sampled, from the first third of the GPU masks. One earlier report is kept.</summary>
        public void SetVisible(NativeArray<uint> masks)
        {
            int count = 0;
            for (int i = 0; i < _words; ++i)
            {
                uint fresh = masks[i];
                _visible[i] = fresh | _visibleNow[i];
                _visibleNow[i] = fresh;
                count += BitCount(_visible[i]);
            }
            VisibleCount = count;
        }

        /// <summary>Which probes have a surface next to them, and which had no valid trace at measuredAt.</summary>
        public void SetGeometry(NativeArray<uint> masks, double measuredAt)
        {
            int count = 0;
            for (int i = 0; i < _words; ++i)
            {
                _useful[i] = masks[MaskWords + i];
                count += BitCount(_useful[i]);
                uint bits = masks[MaskWords * 2 + i], valid = 0u;
                while (bits != 0u)
                {
                    int probe = i * 32 + TrailingZeros(bits);
                    bits &= bits - 1u;
                    if (_traced[probe] >= measuredAt) continue;
                    valid |= 1u << (probe & 31);
                    Forget(probe, 1);
                }
                _waiting[i] = valid;
            }
            UsefulCount = count;
        }

        public int Fill(ActiveProbe[] batch, int budget, double now, float historySeconds)
        {
            _filled = 0;
            _frame++;
            int most = Mathf.Min(MaxBatch, batch.Length);
            budget = Mathf.Min(budget, most);
            // Newly visible probes have nothing to show yet, so they may exceed the budget.
            Take(batch, _visible, _waiting, ref _newVisibleCursor, Mathf.Min(budget * 2, most), 0.0, now, historySeconds);
            Take(batch, _visible, null, ref _visibleCursor, budget * 4 / 5, SettledInterval, now, historySeconds);
            Take(batch, _useful, _waiting, ref _newUsefulCursor, budget, 0.0, now, historySeconds);
            Take(batch, _useful, null, ref _usefulCursor, budget, BackgroundInterval, now, historySeconds);
            Take(batch, _visible, null, ref _visibleCursor, budget, SettledInterval, now, historySeconds);
            return _filled;
        }

        private void Take(ActiveProbe[] batch, uint[] mask, uint[] also, ref int cursor, int limit,
            double interval, double now, float historySeconds)
        {
            if (_filled >= limit || _words == 0) return;
            int word = cursor / 32 % _words;
            uint ahead = uint.MaxValue << (cursor & 31);
            for (int n = 0; n <= _words; ++n)
            {
                int w = _order[word];
                uint bits = mask[w] & ahead;
                if (also != null) bits &= also[w];
                ahead = uint.MaxValue;
                while (bits != 0u)
                {
                    int bit = TrailingZeros(bits);
                    bits &= bits - 1u;
                    int probe = w * 32 + bit;
                    if (_stamp[probe] == _frame) continue;
                    double since = now - _traced[probe];
                    if (since < interval && _visits[probe] >= SettledVisits) continue;
                    Add(ref batch[_filled], probe, since, now, historySeconds);
                    if (++_filled < limit) continue;
                    cursor = word * 32 + bit + 1;
                    if (cursor >= _words * 32) cursor = 0;
                    return;
                }
                if (++word == _words) word = 0;
            }
        }

        private void Add(ref ActiveProbe entry, int probe, double since, double now, float historySeconds)
        {
            entry.Index = (uint)probe;
            entry.History = GiMath.History(_visits[probe], since, historySeconds);
            // Consecutive rotations complement each other, so a probe walks through them in order.
            // Different starting points keep neighbouring probes from sharing the same error.
            entry.Unused = 0u;
            entry.Rotation = ((uint)probe * 2654435761u >> 22) + _turns[probe]++;
            _traced[probe] = now;
            _stamp[probe] = _frame;
            _waiting[probe >> 5] &= ~(1u << (probe & 31));
            if (_visits[probe] < byte.MaxValue) _visits[probe]++;
        }

        /// <summary>Low-discrepancy rotations (Shoemake 1992 over an R3 sequence).</summary>
        public static Vector4[] BuildRotations()
        {
            var table = new Vector4[Rotations];
            for (int i = 0; i < Rotations; ++i)
            {
                double u1 = (0.5 + i * 0.8191725133961644) % 1.0;
                double u2 = (0.5 + i * 0.6710436067037893) % 1.0 * (2.0 * Math.PI);
                double u3 = (0.5 + i * 0.5497004779019703) % 1.0 * (2.0 * Math.PI);
                double a = Math.Sqrt(1.0 - u1), b = Math.Sqrt(u1);
                table[i] = new Vector4((float)(a * Math.Sin(u2)), (float)(a * Math.Cos(u2)), (float)(b * Math.Sin(u3)), (float)(b * Math.Cos(u3)));
            }
            return table;
        }

        private static int BitCount(uint v)
        {
            v -= (v >> 1) & 0x55555555u;
            v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
            return (int)(((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u >> 24);
        }

        private static readonly int[] DeBruijn =
        {
            0, 1, 28, 2, 29, 14, 24, 3, 30, 22, 20, 15, 25, 17, 4, 8, 31, 27, 13, 23, 21, 19, 16, 7, 26, 12, 18, 6, 11, 5, 10, 9
        };

        private static int TrailingZeros(uint v) => DeBruijn[unchecked((v & (~v + 1u)) * 0x077CB531u) >> 27];
    }
}

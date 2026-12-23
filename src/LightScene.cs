using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace TSVoxelGI
{
    /// <summary>Matches GiPointLight in TSVoxelGICommon.hlsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GiPointLight
    {
        public Vector4 PositionRange;
        public Vector4 ColorIntensity;  // negative intensity selects the TSDynamicLights falloff
        public Vector4 DirectionCone;
        public const int Stride = 48;
    }

    internal enum GiLightKind : byte { Native, Scene, Dynamic }

    /// <summary>
    /// Everything that lights the board for GI: sun, ambient colors and local lamps.
    /// Lamps are sorted into a 32x4x32 grid over the voxel volume, so a ray hit only tests the
    /// lamps that matter there. The grid is rebuilt when a lamp appears, moves or disappears, not when a
    /// torch flickers.
    /// </summary>
    internal sealed class LightScene : IDisposable
    {
        public const int MaxLights = 1024;
        private const int ClusterX = 32, ClusterY = 4, ClusterZ = 32;
        private const int ClusterCount = ClusterX * ClusterY * ClusterZ;
        public const int MaxPerCluster = 64;
        private const float TooWeak = 0.001f;   // the shader skips light below 0.002, and flames flicker

        private readonly GiPointLight[] _lights = new GiPointLight[MaxLights];
        private readonly GiLightKind[] _kinds = new GiLightKind[MaxLights];
        private readonly float[] _power = new float[MaxLights];
        private readonly int[] _byPower = new int[MaxLights];
        private readonly uint[] _clusterCounts = new uint[ClusterCount];
        private readonly uint[] _clusterIndices = new uint[ClusterCount * MaxPerCluster];
        private readonly float[] _clusterScores = new float[ClusterCount * MaxPerCluster];
        private readonly bool[] _cut = new bool[MaxLights];
        private readonly Comparison<int> _strongestFirst;
        private readonly Vector4[] _lastPlace = new Vector4[MaxLights];
        private readonly float[] _lastPower = new float[MaxLights];
        private int _lastCount;
        private readonly List<Bounds> _changes = new List<Bounds>(16);
        private Vector3 _clusterOrigin;
        private int _overLimit, _overCluster;    // lamps, not places
        private bool _dirty = true;

        public Color Sky = new Color(0.25f, 0.28f, 0.34f);
        public Color Equator = new Color(0.20f, 0.22f, 0.25f);
        public Color Ground = new Color(0.10f, 0.10f, 0.11f);
        public Vector3 ToSun = Vector3.up;
        public Color Sun = Color.black;
        public bool SunActive;

        public ComputeBuffer Lights { get; private set; }
        public ComputeBuffer ClusterCounts { get; private set; }
        public ComputeBuffer ClusterIndices { get; private set; }
        public int Count { get; private set; }
        public int Dropped => _overLimit + _overCluster;

        /// <summary>Areas where a lamp appeared, vanished, moved or was switched since the last build.</summary>
        public List<Bounds> Changes => _changes;

        public LightScene()
        {
            _strongestFirst = (a, b) => _power[a] == _power[b] ? a.CompareTo(b) : _power[b].CompareTo(_power[a]);
            Lights = new ComputeBuffer(MaxLights, GiPointLight.Stride);
            ClusterCounts = new ComputeBuffer(ClusterCount, sizeof(uint));
            ClusterIndices = new ComputeBuffer(ClusterCount * MaxPerCluster, sizeof(uint));
            Lights.SetData(_lights);
            ClusterCounts.SetData(_clusterCounts);
            ClusterIndices.SetData(_clusterIndices);
        }

        public void Begin()
        {
            _dirty = true;
            Count = 0;
            _overLimit = 0;
        }

        public void Add(in GiPointLight light, GiLightKind kind)
        {
            if (Count == MaxLights) { _overLimit++; return; }
            _lights[Count] = light;
            _kinds[Count] = kind;
            Vector4 c = light.ColorIntensity;
            _power[Count++] = Mathf.Max(c.x, Mathf.Max(c.y, c.z)) * Mathf.Abs(c.w) * light.PositionRange.w;
        }

        /// <summary>A prop may carry a Unity light at the place of its built-in lamp.</summary>
        public bool HasLampAt(Vector3 position, GiLightKind kind)
        {
            for (int i = 0; i < Count; ++i)
            {
                Vector4 p = _lights[i].PositionRange;
                float x = p.x - position.x, y = p.y - position.y, z = p.z - position.z;
                if (_kinds[i] == kind && x * x + y * y + z * z < 0.0225f) return true;
            }
            return false;
        }

        public int CountOf(GiLightKind kind)
        {
            int n = 0;
            for (int i = 0; i < Count; ++i) if (_kinds[i] == kind) n++;
            return n;
        }

        /// <summary>Uploads the lamps if they were collected again. Returns true when their layout changed.</summary>
        public bool End(Vector3 volumeOrigin, Vector3 volumeSize)
        {
            _changes.Clear();
            if (!_dirty && volumeOrigin == _clusterOrigin) return false;
            _dirty = false;
            if (Count > 0) Lights.SetData(_lights, 0, 0, Count);
            if (!TrackChanges() && volumeOrigin == _clusterOrigin) return false;
            _clusterOrigin = volumeOrigin;
            BuildClusters(volumeOrigin, volumeSize);
            return true;
        }

        private bool TrackChanges()
        {
            bool same = Count == _lastCount;
            for (int i = 0; same && i < Count; ++i) same = SamePlace(_lights[i].PositionRange, _lastPlace[i]);
            if (same)
            {
                for (int i = 0; i < Count; ++i)
                {
                    // Torches flicker by a third. A switch or a dimmer goes further.
                    if (_power[i] > _lastPower[i] * 2f || _power[i] < _lastPower[i] * 0.5f)
                    {
                        _changes.Add(Reach(_lastPlace[i]));
                        _lastPower[i] = _power[i];
                    }
                    else _lastPower[i] = Mathf.Lerp(_lastPower[i], _power[i], 0.1f);
                }
                return _changes.Count > 0;
            }

            if (_lastCount > 0)
            {
                for (int i = 0; i < Count; ++i)
                    if (!Contains(_lastPlace, _lastCount, _lights[i].PositionRange, i)) _changes.Add(Reach(_lights[i].PositionRange));
                for (int i = 0; i < _lastCount; ++i)
                {
                    bool found = i < Count && SamePlace(_lights[i].PositionRange, _lastPlace[i]);
                    for (int j = 0; !found && j < Count; ++j) found = SamePlace(_lights[j].PositionRange, _lastPlace[i]);
                    if (!found) _changes.Add(Reach(_lastPlace[i]));
                }
            }
            for (int i = 0; i < Count; ++i)
            {
                _lastPlace[i] = _lights[i].PositionRange;
                _lastPower[i] = _power[i];
            }
            _lastCount = Count;
            return true;
        }

        private static bool Contains(Vector4[] places, int count, Vector4 place, int guess)
        {
            if (guess < count && SamePlace(places[guess], place)) return true;
            for (int i = 0; i < count; ++i) if (SamePlace(places[i], place)) return true;
            return false;
        }

        // Flames sway by a few centimetres. That is not a move.
        private static bool SamePlace(Vector4 a, Vector4 b)
        {
            float x = a.x - b.x, y = a.y - b.y, z = a.z - b.z;
            return x * x + y * y + z * z < 0.0625f && Mathf.Abs(a.w - b.w) <= 0.1f * b.w;
        }

        private static Bounds Reach(Vector4 light) => new Bounds(light, Vector3.one * (light.w * 2f));

        private void BuildClusters(Vector3 origin, Vector3 size)
        {
            Array.Clear(_clusterCounts, 0, ClusterCount);
            Array.Clear(_cut, 0, Count);
            for (int i = 0; i < Count; ++i) _byPower[i] = i;
            SortByPower();
            Vector3 cell = new Vector3(size.x / ClusterX, size.y / ClusterY, size.z / ClusterZ);

            for (int n = 0; n < Count; ++n)
            {
                int light = _byPower[n];
                Vector4 p = _lights[light].PositionRange;
                float strength = _power[light] / Mathf.Max(p.w, 0.01f);
                bool dynamic = _lights[light].ColorIntensity.w < 0f;
                Vector3 pos = (Vector3)p - origin;
                float r = p.w + 0.25f;    // a lamp may sway before the grid is rebuilt
                int x0 = Cell(pos.x - r, cell.x, ClusterX), x1 = Cell(pos.x + r, cell.x, ClusterX);
                int y0 = Cell(pos.y - r, cell.y, ClusterY), y1 = Cell(pos.y + r, cell.y, ClusterY);
                int z0 = Cell(pos.z - r, cell.z, ClusterZ), z1 = Cell(pos.z + r, cell.z, ClusterZ);
                for (int y = y0; y <= y1; ++y)
                for (int z = z0; z <= z1; ++z)
                for (int x = x0; x <= x1; ++x)
                {
                    float dx = Outside(pos.x, x * cell.x, cell.x), dy = Outside(pos.y, y * cell.y, cell.y), dz = Outside(pos.z, z * cell.z, cell.z);
                    float away = dx * dx + dy * dy + dz * dz;
                    if (away >= r * r) continue;
                    float score = strength * GiMath.Falloff(Mathf.Max(0f, (float)Math.Sqrt(away) - 0.25f), p.w, dynamic);
                    if (score > TooWeak) Put(x + ClusterX * (z + ClusterZ * y), light, score);
                }
            }
            _overCluster = 0;
            for (int i = 0; i < Count; ++i) if (_cut[i]) _overCluster++;
            ClusterCounts.SetData(_clusterCounts);
            ClusterIndices.SetData(_clusterIndices);
        }

        /// <summary>A full cell keeps the lamps that are brightest in it, not the brightest on the board.</summary>
        private void Put(int cluster, int light, float score)
        {
            int first = cluster * MaxPerCluster, slot = first + (int)_clusterCounts[cluster];
            if (_clusterCounts[cluster] < MaxPerCluster) _clusterCounts[cluster]++;
            else
            {
                slot = first;
                for (int i = first + 1; i < first + MaxPerCluster; ++i) if (_clusterScores[i] < _clusterScores[slot]) slot = i;
                if (_clusterScores[slot] >= score) { _cut[light] = true; return; }
                _cut[_clusterIndices[slot]] = true;
            }
            _clusterIndices[slot] = (uint)light;
            _clusterScores[slot] = score;
        }

        private void SortByPower()
        {
            // Array.Sort with a Comparison allocates on Mono, so sort in place.
            for (int gap = Count / 2; gap > 0; gap /= 2)
                for (int i = gap; i < Count; ++i)
                {
                    int item = _byPower[i], j = i;
                    for (; j >= gap && _strongestFirst(_byPower[j - gap], item) > 0; j -= gap) _byPower[j] = _byPower[j - gap];
                    _byPower[j] = item;
                }
        }

        private static int Cell(float v, float size, int count) => Mathf.Clamp(Mathf.FloorToInt(v / size), 0, count - 1);

        private static float Outside(float v, float low, float size) => v < low ? low - v : v > low + size ? v - low - size : 0f;

        public void Dispose()
        {
            Lights?.Release();
            ClusterCounts?.Release();
            ClusterIndices?.Release();
            Lights = ClusterCounts = ClusterIndices = null;
        }
    }
}

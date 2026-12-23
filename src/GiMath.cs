using UnityEngine;

namespace TSVoxelGI
{
    internal static class GiMath
    {
        /// <summary>Seconds in which old probe light fades, for a stability slider from 0.60 to 0.97.</summary>
        public static float HistorySeconds(float stability) =>
            Mathf.Lerp(0.35f, 2.8f, Mathf.Pow((Mathf.Clamp(stability, 0.60f, 0.97f) - 0.60f) / 0.37f, 1.4f));

        /// <summary>
        /// Weight of the stored light when a probe is traced again. A new probe forgets quickly, because
        /// the light of its neighbours is still growing. Later, light follows changes at the chosen
        /// speed, but one noisy trace never replaces more than a tenth, however rare the visits are.
        /// </summary>
        public static float History(int visits, double secondsSinceTrace, float historySeconds)
        {
            if (visits <= 0) return 0f;
            float byTime = Mathf.Clamp(Mathf.Exp(-(float)secondsSinceTrace / historySeconds), 0.90f, 0.985f);
            return Mathf.Min(visits < 8 ? visits / (visits + 1.5f) : visits / (visits + 2f), byTime);
        }

        public static int Mod(int x, int m)
        {
            int r = x % m;
            return r < 0 ? r + m : r;
        }

        /// <summary>
        /// Color that Unity's built-in pipeline gives a light. Unless the project uses linear
        /// intensities, the intensity goes through the gamma curve together with the color.
        /// </summary>
        public static Color LightColor(Color color, float intensity, bool linearSpace, bool linearIntensity)
        {
            if (!linearSpace) return Positive(color * intensity);
            return Positive(linearIntensity ? color.linear * intensity : (color * intensity).linear);
        }

        public static Color Positive(Color c) => new Color(Mathf.Max(0f, c.r), Mathf.Max(0f, c.g), Mathf.Max(0f, c.b), 1f);

        public static float MaxChannel(Color c) => Mathf.Max(c.r, Mathf.Max(c.g, c.b));

        /// <summary>
        /// TaleSpire builds a point sphere with diameter 2 * range. A spotlight instead has pyramid
        /// depth range and half-width range * tan(halfAngle).
        /// </summary>
        public static Vector4 NativeCone(Matrix4x4 localToWorld, float range)
        {
            Vector3 forward = localToWorld.GetColumn(2);
            float depthSq = forward.sqrMagnitude;
            if (depthSq < 1e-8f || depthSq > range * range * 2.25f)
                return new Vector4(0f, -1f, 0f, -2f);
            Vector3 side = localToWorld.GetColumn(0);
            float cosine = Mathf.Sqrt(depthSq / (depthSq + side.sqrMagnitude));
            forward /= Mathf.Sqrt(depthSq);
            return new Vector4(forward.x, forward.y, forward.z, Mathf.Min(0.99999f, cosine));
        }
    }
}

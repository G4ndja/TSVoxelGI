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

        /// <summary>
        /// Center of the lit area for a camera that looks at a target. With a low camera the target can
        /// be behind the next house, so the center moves towards the camera, but never up: under a
        /// steep camera the ground would drop out of the probe grid.
        /// </summary>
        public static Vector3 Focus(Vector3 eye, Vector3 target)
        {
            Vector3 way = target - eye;
            way.y = 0f;
            float length = way.magnitude;
            return length <= 14f ? target : target - way * (1f - Mathf.Max(14f / length, 0.7f));
        }

        /// <summary>The same for a camera without a target, from the distance to what it shows.</summary>
        public static Vector3 FreeFocus(Vector3 eye, Vector3 forward, float distance)
        {
            Vector3 way = forward * distance;
            float flat = Mathf.Sqrt(way.x * way.x + way.z * way.z);
            // With a level view, far hills must not pull the light away from what is close.
            if (flat > 24f) way = new Vector3(way.x * 24f / flat, way.y, way.z * 24f / flat);
            return Focus(eye, eye + way);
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

        /// <summary>The same as LightFalloff in TSVoxelGIDDGI.compute.</summary>
        public static float Falloff(float distance, float range, bool dynamicLight)
        {
            float x = distance / range;
            if (x >= 1f) return 0f;
            return dynamicLight
                ? (1f - x * x) * (1f - x * x) / (1f + 0.24f * distance * distance)
                : Mathf.Clamp01((1f - x) * 5f) / (1f + 25f * x * x);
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

using UnityEngine;

namespace TSVoxelGIprototipe
{
    internal static class GiMath
    {
        public static float HistoryTimeConstant(float stability)
        {
            float slider = Mathf.Clamp(stability, 0.60f, 0.97f);
            return Mathf.Lerp(0.35f, 2.8f, Mathf.Pow((slider - 0.60f) / 0.37f, 1.4f));
        }

        public static float Retention(double last, double now, float tau) =>
            last <= 0 ? 0f : Mathf.Exp(-(float)System.Math.Max(0, now - last) / tau);

        // TaleSpire builds a point sphere with diameter 2 * range. A spotlight
        // instead has pyramid depth range and half-width range * tan(halfAngle).
        // LocalToWorld already contains the final orientation for dynamic lights.
        internal static Vector4 NativeCone(Matrix4x4 localToWorld, float range)
        {
            Vector3 forward = localToWorld.GetColumn(2);
            float depthSq = forward.sqrMagnitude;
            if (depthSq < 1e-8f || depthSq > range * range * 2.25f)
                return new Vector4(0f, -1f, 0f, -2f);
            Vector3 side = localToWorld.GetColumn(0);
            float cosine = Mathf.Sqrt(depthSq / (depthSq + side.sqrMagnitude));
            forward *= 1f / Mathf.Sqrt(depthSq);
            return new Vector4(forward.x, forward.y, forward.z, Mathf.Min(0.99999f, cosine));
        }
    }
}

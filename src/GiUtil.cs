using UnityEngine;

namespace TSVoxelGI
{
    internal static class GiUtil
    {
        public static void Destroy(Object target)
        {
            if (target == null) return;
            if (target is RenderTexture texture) texture.Release();
            if (Application.isPlaying) Object.Destroy(target);
            else Object.DestroyImmediate(target);
        }

        public static void Vector(ComputeShader shader, int id, Vector3 v, float w) => shader.SetVector(id, new Vector4(v.x, v.y, v.z, w));

        public static void Color(ComputeShader shader, int id, Color c, float w) => shader.SetVector(id, new Vector4(c.r, c.g, c.b, w));

        public static void Color(Material material, int id, Color c, float w) => material.SetVector(id, new Vector4(c.r, c.g, c.b, w));
    }
}

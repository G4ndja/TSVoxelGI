using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using TSVoxelGIprototipe;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public class VoxelRegression
{
    const int X = 192, Z = 192, V = X * Z * 64, P = 32 * 32 * 10, W = 1024, H = 640;
    const string T = "_TSVGI_";
    readonly List<ComputeBuffer> bufs = new List<ComputeBuffer>();
    readonly List<Object> toDestroy = new List<Object>();
    uint[] bits = new uint[V / 32], coarse = new uint[V / 64];
    ComputeBuffer occ, low, states, alb, candidates, surfaceLight;
    RenderTexture irr, dist, target;
    Material mat; ComputeShader dd; AssetBundle bundle;
    struct BatchEntry
    {
        public uint Index;
        public float Retention;
    }
    static int checks;
    static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
        ++checks;
    }
    static void Log(string msg)
    {
        Debug.Log("REGRESS " + msg);
    }
    public static void Run()
    {
        Log(SystemInfo.graphicsDeviceName + " " + SystemInfo.graphicsDeviceType);
        checks = 0;
        var a = new VoxelRegression();
        try
        {
            a.Tests();
        }
        finally
        {
            foreach (var b in a.bufs) b.Release();
            foreach (var ob in a.toDestroy) Object.DestroyImmediate(ob);
            if (a.bundle) a.bundle.Unload(true);
        }
        Log("PASSED " + checks + " checks");
    }
    ComputeBuffer Buf(int size, int stride = 4)
    {
        var b = new ComputeBuffer(size, stride);
        bufs.Add(b);
        return b;
    }
    RenderTexture RT(int w, int h, RenderTextureFormat fmt = RenderTextureFormat.ARGBFloat)
    {
        var t = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear);
        t.wrapMode = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Bilinear;
        t.enableRandomWrite = fmt == RenderTextureFormat.RGHalf || fmt == RenderTextureFormat.ARGBHalf;
        t.Create();
        toDestroy.Add(t);
        return t;
    }
    void Fill(RenderTexture t, Color c)
    {
        var prev = RenderTexture.active;
        RenderTexture.active = t;
        GL.Clear(false, true, c);
        RenderTexture.active = prev;
    }
    void Tex(string name, Color c)
    {
        var t = RT(4, 4);
        Fill(t, c);
        mat.SetTexture(name, t);
    }
    void Age(float age)
    {
        Vector4[] p = new Vector4[P];
        for (int i = 0; i < P; i++)
            p[i].w = age;
        states.SetData(p);
    }
    void SetCell(int x, int y, int z)
    {
        int i = x + X * (z + Z * y);
        bits[i >> 5] |= 1u << (i & 31);
        coarse[(x >> 2) + 48 * ((z >> 2) + 48 * (y >> 2))] = 1u;
    }
    void Layout(params Vector3Int[] cells)
    {
        Array.Clear(bits, 0, bits.Length);
        Array.Clear(coarse, 0, coarse.Length);
        foreach (var c in cells)
            SetCell(32 + c.x, 16 + c.y, 32 + c.z);
        occ.SetData(bits);
        low.SetData(coarse);
    }
    int flat = 32 + X * (32 + Z * 16);
    float Sample(Vector3 pos, int pass = 3, int debug = 1, float view = 0f, float normal = .22f)
    {
        var M = Matrix4x4.zero;
        M.SetColumn(3, new Vector4(pos.x, pos.y, pos.z, 1));
        mat.SetMatrix(T + "InvViewProj", M);
        mat.SetVector(T + "DebugParams", new Vector4(debug, 1, 1, 0));
        mat.SetVector(T + "CompositeParams", new Vector4(1, 1, normal, view));
        var cmd = new CommandBuffer();
        cmd.SetRenderTarget(target);
        cmd.ClearRenderTarget(false, true, new Color(-99, -99, -99, -99));
        cmd.SetGlobalVector("_ProjectionParams", new Vector4(1, .1f, 100, .01f));
        cmd.SetGlobalVector("_WorldSpaceCameraPos", new Vector4(0, 10, -2, 1));
        if (pass == 4)
        {
            cmd.SetRandomWriteTarget(1, candidates, false);
            cmd.SetRandomWriteTarget(2, surfaceLight, false);
        }
        cmd.DrawProcedural(Matrix4x4.identity, mat, pass, MeshTopology.Triangles, 6, 1);
        cmd.ClearRandomWriteTargets();
        Graphics.ExecuteCommandBuffer(cmd);
        cmd.Release();
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = target;
        var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
        pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
        float value = pixel.GetPixel(0, 0).r;
        Object.DestroyImmediate(pixel);
        RenderTexture.active = prev;
        return value;
    }
    uint ReadU(ComputeBuffer b)
    {
        uint[] a = { 0 };
        b.GetData(a, 0, flat, 1);
        return a[0];
    }
    public static void BuildAndRun()
    {
        BuildVoxelGiShader.Build();
        Run();
    }
    void Tests()
    {
        bundle = AssetBundle.LoadFromFile(Path.GetFullPath("Build/tsvoxelgi.bundle"));
        mat = new Material(bundle.LoadAsset<Shader>("Assets/TSVoxelGI.shader"));
        toDestroy.Add(mat);
        dd = bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIDDGI.compute");
        Check(mat.passCount == 8 && mat.shader.isSupported, "Unsupported composite shader");
        occ = Buf(bits.Length);
        low = Buf(coarse.Length);
        states = Buf(P, 16);
        alb = Buf(V);
        candidates = Buf(V);
        surfaceLight = Buf(V);
        var zero = new uint[V];
        candidates.SetData(zero);
        surfaceLight.SetData(zero);
        alb.SetData(zero);
        Age(12);
        Layout();
        irr = RT(W, H, RenderTextureFormat.ARGBHalf);
        dist = RT(2 * W, 2 * H, RenderTextureFormat.RGHalf);
        Fill(irr, new Color(1, 1, 1, 1));
        Fill(dist, new Color(3, 9, 0, 1));
        target = RT(1, 1);
        mat.SetBuffer(T + "ProbeStates", states);
        mat.SetBuffer(T + "VoxelBits", occ);
        mat.SetBuffer(T + "VoxelAlbedo", alb);
        mat.SetTexture(T + "IrradianceAtlas", irr);
        mat.SetTexture(T + "DistanceAtlas", dist);
        Tex("_CameraDepthTexture", new Color(.5f, 0, 0, 1));
        Tex("_CameraGBufferTexture0", new Color(.5f, .5f, .5f, 1));
        Tex("_CameraGBufferTexture1", new Color(.1f, .1f, .1f, .2f));
        Tex("_CameraGBufferTexture2", new Color(.8f, .9f, .5f, 1));
        Tex(T + "SceneCopy", new Color(.1f, .1f, .1f, 1));
        Tex(T + "GBufferAmbientCopy", new Color(.1f, .1f, .1f, 1));
        Vector4 grid = new Vector4(-16, -8, -16, .5f);
        Vector4 origin = new Vector4(-16, -3, -16, 1);
        Vector4 sp = new Vector4(1, 1, 1, 2.598f);
        Vector4 inv = new Vector4(1f / W, 1f / H, .5f / W, .5f / H);
        mat.SetVector(T + "GridOriginSize", grid);
        mat.SetVector(T + "ProbeOrigin", origin);
        mat.SetVector(T + "ProbeSpacing", sp);
        mat.SetVector(T + "ProbeGridDim", new Vector4(32, 10, 32, P));
        mat.SetVector(T + "AtlasLayout", new Vector4(128, 80, 0, 0));
        mat.SetVector(T + "AtlasInvSize", inv);
        mat.SetVector(T + "ScrollOffset", Vector4.zero);
        foreach (string c in new[] { "Sky", "Equator", "Ground" })
            mat.SetVector(T + "Vanilla" + c, new Vector4(.2f, .2f, .2f, 1));
        mat.SetVector(T + "FeedbackParams", new Vector4(0, 0, 1, 0));
        var mid = new Vector3(.25f, .25f, .25f);
        Check(Mathf.Abs(Sample(mid) - 1) < .001f && Mathf.Abs(Sample(mid, 3, 0) - .5f) < .001f, "Constant field");
        Check(Sample(mid, 3, 4) > .99f && Mathf.Abs(Sample(mid, 3, 5) - .8f) < .01f, "Confidence and Geo Normal");
        Log($"constant GI={Sample(mid):G6} final={Sample(mid, 3, 0):G6} before={Sample(mid, 3, 3):G6} geoN.r={Sample(mid, 3, 5):G4}");
        foreach (float age in new[] { .25f, -1, 12 })
        {
            Age(age);
            Check(Mathf.Abs(Sample(mid, 3, 0) - (age < 1 ? .1f : .5f)) < .001f, "Ambient fallback");
            Check(Mathf.Abs(Sample(mid, 3, 4) - (age < 1 ? 0 : 1)) < .001f, "Probe confidence");
            Log($"age={age} GI={Sample(mid):G6} final={Sample(mid, 3, 0):G6}");
        }
        // Confirmed inactive wall probes must preserve corner confidence while active room probes exist.
        var cornerStates = new Vector4[P];
        for (int py = 0; py < 10; ++py)
        for (int pz = 0; pz < 32; ++pz)
        for (int px = 0; px < 32; ++px)
            cornerStates[px + 32 * (pz + 32 * py)].w = px == 16 ? -1f : 12f;
        states.SetData(cornerStates);
        Check(Sample(mid, 3, 4) > .99f && Mathf.Abs(Sample(mid) - 1f) < .001f, "Inactive wall probes eroded corner confidence");

        // Wall-leak guard: when all indoor probes are inactive and only an occluded probe behind the wall
        // remains active, smoothstep(0, 0.002, sumWeight) must prevent normalizing its ~2.5e-5 weight to 1.0.
        Fill(dist, new Color(.1f, .01f, 0, 1));
        for (int i = 0; i < P; ++i) cornerStates[i].w = -1f;
        cornerStates[16 + 32 * (16 + 32 * 3)].w = 12f;
        states.SetData(cornerStates);
        float leaked = Sample(mid, 3, 1);
        Log($"wall-leak guard behind-wall occluded GI={leaked:G6}");
        Check(leaked < .005f, "Occluded probe behind wall leaked past wall-leak guard");
        Age(12);
        Fill(dist, new Color(3, 9, 0, 1));
        // Lower 4 layers dim, upper 6 bright. Identical probes across X/Z.
        var dim = RT(W, H, RenderTextureFormat.ARGBHalf);
        // Official RTXGI perceptual blend (pow(2.5) average -> result^2) must match the exact
        // wrap-weighted analytical expectation and stay symmetric around 0.5 with zero discontinuity.
        Fill(dim, Color.black);
        Graphics.CopyTexture(dim, 0, 0, 0, 0, W, H * 4 / 10, irr, 0, 0, 0, 0);
        Tex("_CameraGBufferTexture2", new Color(1, .5f, .5f, 1));
        float[] mixedVals = new float[3];
        float[] fractions = { .25f, .5f, .75f };
        for (int fi = 0; fi < fractions.Length; ++fi)
        {
            float fraction = fractions[fi];
            float mixed = Sample(new Vector3(.5f, fraction, .5f), 3, 1, 0, 0);
            mixedVals[fi] = mixed;
            float d0 = Mathf.Sqrt(.5f + fraction * fraction);
            float d1 = Mathf.Sqrt(.5f + (1f - fraction) * (1f - fraction));
            float w0 = ((.5f + .25f / d0) * (.5f + .25f / d0) + .2f + (.5f - .25f / d0) * (.5f - .25f / d0) + .2f) * (1f - fraction);
            float w1 = ((.5f + .25f / d1) * (.5f + .25f / d1) + .2f + (.5f - .25f / d1) * (.5f - .25f / d1) + .2f) * fraction;
            float p = w1 / (w0 + w1);
            float expected = p * p;
            Log($"perceptual mixed fraction={fraction:G4} received={mixed:G5} expected={expected:G5}");
            Check(Mathf.Abs(mixed - expected) < .002f, "RTXGI perceptual interpolation mismatch");
        }
        Check(Mathf.Abs(Mathf.Sqrt(mixedVals[0]) + Mathf.Sqrt(mixedVals[2]) - 1f) < .002f, "RTXGI perceptual interpolation asymmetry");

        // Passes 0,1,2 with +8cm vertical seam bias on a sculpted floor spanning Y in [-0.04, +0.05]:
        // the entire floor & pebbles must land cleanly inside one single floor voxel layer (y=15).
        Layout();
        mat.SetVector(T + "GridOriginSize", new Vector4(-16 + .0037f, -8 + .08f, -16 + .0037f, .5f));
        var floorMesh = new Mesh();
        toDestroy.Add(floorMesh);
        Vector3 FloorPt(float u, float v)
        {
            return new Vector3(.0037f + u, -.04f + .09f * (u * 2f), .0037f + v);
        }
        floorMesh.vertices = new[] { FloorPt(0, 0), FloorPt(0, .5f), FloorPt(.5f, .5f), FloorPt(.5f, 0) };
        floorMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        floorMesh.RecalculateNormals();
        var transforms = Buf(1, 64);
        transforms.SetData(new[] { Matrix4x4.identity });
        mat.SetBuffer("TS_Zone_MasterTransformBuffer", transforms);
        mat.SetInt("TS_Zone_AssetMeshRendererOffset", 0);
        mat.SetVector(T + "MeshAlbedo", new Vector4(.5f, .5f, .5f, 1));
        var rt = RT(384, 384, RenderTextureFormat.R8);
        var vc = new CommandBuffer();
        vc.SetRenderTarget(rt);
        vc.SetRandomWriteTarget(1, occ, false);
        vc.SetRandomWriteTarget(2, alb, false);
        for (int p = 0; p < 3; p++)
        {
            vc.SetViewport(new Rect(0, 0, 384, p == 2 ? 384 : 128));
            vc.DrawMesh(floorMesh, Matrix4x4.identity, mat, 0, p);
        }
        vc.ClearRandomWriteTargets();
        Graphics.ExecuteCommandBuffer(vc);
        vc.Release();
        var data = new uint[bits.Length];
        occ.GetData(data);
        uint Occupied(int n)
        {
            return (data[n >> 5] >> (n & 31)) & 1;
        }
        Check(Occupied(flat - X * Z) == 1 && Occupied(flat) == 0, "Sculpted floor split across vertical voxel seam");
        Log($"floor +8cm seam bias y15={Occupied(flat - X * Z)} y16={Occupied(flat)}");

        Layout(Vector3Int.zero);
        Tex("_CameraGBufferTexture2", new Color(.8f, .9f, .5f, 1));
        mat.SetVector(T + "GridOriginSize", grid);
        int k = dd.FindKernel("CSRayTraceProbes");
        var ids = Buf(1, 8);
        ids.SetData(new[] { Vector2.zero });
        var rays = Buf(64, 16);
        var nl = Buf(1, 48);
        var counts = Buf(128);
        var indices = Buf(4096);
        void Bind(string key, ComputeBuffer buf)
        {
            dd.SetBuffer(k, T + key, buf);
        }
        Bind("ActiveProbeIndices", ids);
        Bind("ProbeStatesRO", states);
        Bind("VoxelBits", occ);
        Bind("CoarseGrid", low);
        Bind("VoxelAlbedo", alb);
        Bind("SurfaceLight", surfaceLight);
        Bind("RayResultsRW", rays);
        Bind("Lights", nl);
        Bind("LightClusterCounts", counts);
        Bind("LightClusterIndices", indices);
        dd.SetTexture(k, T + "IrradianceAtlasRO", irr);
        dd.SetTexture(k, T + "DistanceAtlasRO", dist);
        dd.SetInts(T + "ProbeGridDim", 32, 10, 32, P);
        dd.SetInts(T + "AtlasLayout", 128, 80, 0, 0);
        dd.SetInts(T + "ScrollOffset", 0, 0, 0, 0);
        dd.SetInts(T + "BatchParams", 0, 1, 48, 0);
        dd.SetVector(T + "ProbeSpacing", sp);
        dd.SetVector(T + "GridOriginSize", grid);
        dd.SetVector(T + "AtlasInvSize", inv);
        dd.SetVector(T + "SkyColor", Vector4.zero);
        dd.SetVector(T + "GroundColor", Vector4.zero);
        dd.SetVector(T + "EquatorColor", new Vector4(0, 0, 0, 1.5f));
        dd.SetVector(T + "SunDirIntensity", Vector4.zero);
        dd.SetVector(T + "SunColor", Vector4.zero);
        Vector4 Probe(int sign, float tick = 1)
        {
            dd.SetVector(T + "ProbeOrigin", new Vector4(.25f - sign, .25f, .25f, tick));
            float z = 47f / 48f, x = Mathf.Sqrt(1 - z * z);
            dd.SetVector(T + "RayRotRow0", new Vector4(x * sign, 0, z * sign, 0));
            dd.SetVector(T + "RayRotRow1", new Vector4(0, 1, 0, 0));
            dd.SetVector(T + "RayRotRow2", new Vector4(-z * sign, 0, x * sign, 0));
            dd.Dispatch(k, 1, 1, 1);
            var res = new Vector4[64];
            rays.GetData(res);
            return res[0];
        }
        var voxel = bundle.LoadAsset<ComputeShader>("Assets/TSVoxelGIVoxel.compute");
        int resolve = voxel.FindKernel("CSResolveAlbedo");
        voxel.SetBuffer(resolve, T + "VoxelAlbedoRW", alb);
        voxel.SetBuffer(resolve, T + "FeedbackCandidates", candidates);
        voxel.SetBuffer(resolve, T + "SurfaceLightRW", surfaceLight);
        dd.SetVector(T + "BlendParams", new Vector4(1, .22f, .16f, 1));
        mat.SetVector(T + "FeedbackParams", new Vector4(0, 0, 4, 4));
        uint previous = 0;
        foreach (bool flip in new[] { false, true })
        {
            alb.SetData(new uint[] { 0 }, 0, flat, 1);
            foreach (float input in flip ? new[] { 3f, .1f } : new[] { .1f, 3f })
            {
                Tex(T + "SceneCopy", new Color(input, input, input, 1));
                Tex(T + "PreDirect", new Color(input, input, input, 1));
                Tex("_CameraGBufferTexture0", input > 1 ? Color.green : Color.red);
                Sample(mid, 4);
            }
            uint winner = ReadU(candidates);
            voxel.Dispatch(resolve, V / 256, 1, 1);
            Check(winner != 0 && ReadU(candidates) == 0 && ReadU(alb) != 0, "Albedo resolve");
            if (flip)
                Check(previous == ReadU(alb), "Feedback order changed result");
            previous = ReadU(alb);
            var l = Probe(1);
            var r = Probe(-1);
            Log($"feedback albedo={previous:X8} bounceL={l.x:G6} bounceR={r.x:G6} hit={l.w:G6}");
            Check(l.x == 0 && r.x == 0 && Mathf.Abs(l.w - .75f) < .001f && Mathf.Abs(r.w - .75f) < .001f, "Screen light leak");
        }
        // Equal scene and pre-light values must cancel even on the very face
        // being traced. An actual increase may contribute only on that face.
        Tex("_CameraGBufferTexture2", new Color(1, .5f, .5f, 1));
        Tex("_CameraGBufferTexture0", new Color(.6f, .5f, .35f, 1));
        Tex(T + "PreDirectSource", new Color(3, 3, 3, 1));
        Check(Mathf.Abs(Sample(mid, 6) - 3f) < .001f, "Pre-direct capture");
        var stage = RT(1, 1);
        void Observe(Color pre, Color after, float gloss, Color baked)
        {
            surfaceLight.SetData(new uint[] { 0 }, 0, flat, 1);
            Tex(T + "PreDirectSource", pre);
            Sample(mid, 6);
            Graphics.CopyTexture(target, stage);
            mat.SetTexture(T + "PreDirect", stage);
            Tex(T + "SceneCopy", after);
            Tex(T + "GBufferAmbientCopy", baked);
            Tex("_CameraGBufferTexture1", new Color(.04f, .04f, .04f, gloss));
            Sample(mid, 4);
            voxel.Dispatch(resolve, V / 256, 1, 1);
        }
        Color room = new Color(.12f, .12f, .12f, 1);
        Color gleam = new Color(3, 3, 3, 1);
        Observe(gleam, gleam, .1f, room);
        Check(Probe(-1).x == 0 && Probe(1).x == 0, "Static reflection leaked");
        Observe(room, gleam, .95f, room);
        Check(Probe(-1).x == 0 && Probe(1).x == 0, "Glossy highlight leaked");
        Observe(room, room, .2f, new Color(1.4f, .6f, .1f, 1));
        Check(Probe(-1).x > .5f && Probe(1).x == 0, "Pre-reflection emitter");
        Observe(room, new Color(.92f, .42f, .15f, 1), .1f, room);
        uint measured = ReadU(surfaceLight);
        // Zero/glossy samples in the same frame must not erase bright cached radiance.
        Tex(T + "SceneCopy", room);
        Tex("_CameraGBufferTexture1", new Color(.04f, .04f, .04f, .95f));
        Sample(mid, 4);
        Check(ReadU(surfaceLight) == measured, "Zero/glossy feedback overwrote bright surface light");
        var warm = Probe(-1);
        var back = Probe(1);
        Log($"direct front=({warm.x:G4}, {warm.y:G4}, {warm.z:G4}) back={back.x:G4}");
        Check(warm.x > .5f && warm.y > .1f && warm.z < .1f && back.x == 0, "Directional diffuse feedback");
        // Unattributed/emissive cache must stay neutral 1.0 (zero TorchBounce cross-talk).
        dd.SetVector(T + "EquatorColor", new Vector4(0, 0, 0, 3.0f));
        Check(Mathf.Abs(Probe(-1).x - warm.x) < .001f, "TorchBounce cross-talked into unattributed surface light");
        dd.SetVector(T + "EquatorColor", new Vector4(0, 0, 0, 1.5f));
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 1));
        Check(Probe(-1).x == 0, "Screen cache switch");
        dd.SetVector(T + "SunDirIntensity", new Vector4(1, 0, 0, 0));
        dd.SetVector(T + "SunColor", Vector4.one);
        dd.SetVector(T + "BlendParams", new Vector4(1, .22f, .16f, 1));
        Check(Probe(-1).x < .0001f, "Muted sun routed to lamp bounce");
        dd.SetVector(T + "SunColor", Vector4.zero);
        dd.SetVector(T + "BlendParams", new Vector4(1, .22f, .16f, 1));
        for (int i = 0; i < 10; ++i) voxel.Dispatch(resolve, V / 256, 1, 1);
        Check(Probe(-1).x == 0 && ReadU(surfaceLight) == 0, "Stale offscreen illumination");

        alb.SetData(new uint[] { 0x01808080 }, 0, flat, 1);
        dd.SetVector(T + "SunColor", Vector4.one);
        dd.SetVector(T + "SunDirIntensity", new Vector4(1, 0, 0, 1));
        foreach (int blocker in new[] { 0, 40, 48 })
        {
            Layout(Vector3Int.zero);
            for (int x = 32; x < 100; x += 4)
                SetCell(x, 17, 32);
            if (blocker > 0)
                SetCell(32 + blocker, 16, 32);
            occ.SetData(bits);
            low.SetData(coarse);
            Check(blocker == 0 ? Probe(-1).x > .1f : Probe(-1).x == 0, "Solar blocker at " + blocker);
            Log($"sun at distance={blocker * .5f} result={Probe(-1).x:G6}");
        }

        float tau = GiMath.HistoryTimeConstant(.97f);
        float at60 = GiMath.Retention(1, 1 + 235.0 / 60, tau);
        float at120 = GiMath.Retention(1, 1 + 235.0 / 120, tau);
        Check(Mathf.Abs(at60 - at120 * at120) < 1e-5f && at60 < .25f, "History depends on FPS");
        Check(GiMath.Retention(0, 1, tau) == 0 && GiMath.Retention(1, 120, tau) < .0001f, "Expired history");
        Log($"history 235 frames at 60 FPS={at60:G5}, at 120 FPS={at120:G5}");

        // Use the same matrices as TaleSpire's native point and spot volumes.
        Layout(Vector3Int.zero);
        dd.SetVector(T + "SunColor", Vector4.zero);
        dd.SetInts(T + "BatchParams", 0, 1, 48, 1);
        var ones = new uint[128];
        for (int i = 0; i < ones.Length; ++i) ones[i] = 1;
        counts.SetData(ones);
        indices.SetData(new uint[4096]);
        var pos = new Vector4(2.5f, .25f, .25f, 5f);
        var point = GiMath.NativeCone(Matrix4x4.Scale(Vector3.one * 10), 5);
        Check(point.w == -2, "Native point");
        foreach (float angle in new[] { -90f, 90f })
        {
            var matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0, angle, 0), new Vector3(5, 5, 5));
            var spot = GiMath.NativeCone(matrix, 5);
            Check(Mathf.Abs(spot.w - Mathf.Sqrt(.5f)) < .0001f, "Native spot angle");
            nl.SetData(new[] { pos, Vector4.one, spot });
            float result = Probe(-1).x;
            Log($"spot angle={angle} result={result:G6}");
            Check(angle < 0 ? result > 0 : result == 0, "Native spot direction");
        }

        // Distance blend applies +0.35*voxelSize (+0.175m) midpoint offset, instant reset on fresh
        // probes (age <= 2.0), and a >= 0.93 static hysteresis floor on mature probes (age > 4.5).
        var samples = new Vector4[64];
        for (int i = 0; i < samples.Length; i++) samples[i].w = 1;
        rays.SetData(samples);
        int kd = dd.FindKernel("CSBlendDistance");
        dd.SetBuffer(kd, T + "ActiveProbeIndices", ids);
        dd.SetBuffer(kd, T + "ProbeStatesRO", states);
        dd.SetBuffer(kd, T + "RayResultsRO", rays);
        dd.SetTexture(kd, T + "DistanceAtlasRW", dist);
        const float midDist = 1f + 0.35f * 0.5f;
        const float midDistSq = midDist * midDist;
        Age(1.5f);
        Fill(dist, new Color(2, 4, 0));
        ids.SetData(new[] { new Vector2(0f, .95f) });
        dd.Dispatch(kd, 1, 1, 1);
        {
            var reqFresh = AsyncGPUReadback.Request(dist, 0, 7, 1, 7, 1, 0, 1, TextureFormat.RGBAFloat);
            reqFresh.WaitForCompletion();
            Check(!reqFresh.hasError, "Fresh distance atlas readback");
            var actualFresh = reqFresh.GetData<Color>()[0];
            Check(Mathf.Abs(actualFresh.r - midDist) < .015f &&
                Mathf.Abs(actualFresh.g - midDistSq) < .02f, "Fresh distance midpoint got " + actualFresh);
        }
        Age(10);
        foreach (float retention in new[] { 0f, .25f, .97f })
        {
            Fill(dist, new Color(2, 4, 0));
            ids.SetData(new[] { new Vector2(0f, retention) });
            dd.Dispatch(kd, 1, 1, 1);
            var request = AsyncGPUReadback.Request(dist, 0, 7, 1, 7, 1, 0, 1, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            Check(!request.hasError, "Distance atlas readback");
            var actual = request.GetData<Color>()[0];
            float effH = Mathf.Max(retention, .93f);
            float expR = Mathf.Lerp(midDist, 2f, effH);
            float expG = Mathf.Lerp(midDistSq, 4f, effH);
            Check(Mathf.Abs(actual.r - expR) < .015f &&
                Mathf.Abs(actual.g - expG) < .02f, "Distance history " + retention + " got " + actual);
        }

        // Remove one occupied cell. Its coarse block must be traversable, but
        // dependent history must still be invalidated in the scrolled grid.
        Layout(Vector3Int.zero);
        var history = Buf(V / 32);
        int clear = voxel.FindKernel("CSClearVoxels");
        voxel.SetBuffer(clear, T + "PreviousBits", history);
        voxel.SetBuffer(clear, T + "VoxelBitsRW", occ);
        voxel.SetBuffer(clear, T + "CoarseGridRW", low);
        voxel.SetBuffer(clear, T + "VoxelAlbedoRW", alb);
        voxel.SetBuffer(clear, T + "FeedbackCandidates", candidates);
        voxel.SetBuffer(clear, T + "SurfaceLightRW", surfaceLight);
        voxel.SetInt(T + "ClearSurfaceCache", 1);
        voxel.Dispatch(clear, V / 256, 1, 1);
        int compare = voxel.FindKernel("CSBuildCoarseGrid");
        voxel.SetBuffer(compare, T + "PreviousBits", history);
        voxel.SetBuffer(compare, T + "VoxelBitsRO", occ);
        voxel.SetBuffer(compare, T + "CoarseGridRW", low);
        voxel.SetBuffer(compare, T + "VoxelAlbedoRW", alb);
        voxel.SetInts(T + "ReprojectShift", 0, 0, 0, 0);
        voxel.Dispatch(compare, 12, 4, 12);
        low.GetData(coarse);
        Check(coarse[8 + 48 * (8 + 48 * 4)] == 2u, "Removed wall detected");
        int reset = dd.FindKernel("CSClearProbes");
        dd.SetBuffer(reset, T + "ProbeStatesRW", states);
        dd.SetBuffer(reset, T + "CoarseGrid", low);
        dd.SetTexture(reset, T + "DistanceAtlasRW", dist);
        dd.SetTexture(reset, T + "IrradianceAtlasRW", irr);
        dd.SetVector(T + "ProbeOrigin", Vector4.zero);
        dd.SetInts(T + "ScrollOffset", 31, 0, 0, 0);
        dd.SetInts(T + "ClearScrollMin", 0, 0, 0, 1);
        dd.Dispatch(reset, P / 64, 1, 1);
        var probes = new Vector4[P];
        states.GetData(probes);
        Check(probes[31].w == .25f && probes[14].w == 10f, "Near and far history after wall removal");
        voxel.Dispatch(clear, V / 256, 1, 1);
        voxel.Dispatch(compare, 12, 4, 12);
        low.GetData(coarse);
        Check(coarse[8 + 48 * (8 + 48 * 4)] == 0u, "Stable empty space must not invalidate again");

        // Warm a previously invalidated slot through the complete DDGI pipeline.
        // Index 31 is at the origin after the scroll. Slot 14 must remain untouched.
        ids.SetData(new[] { new BatchEntry { Index = 31, Retention = .95f } });
        dd.SetInts(T + "BatchParams", 0, 1, 48, 0);
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 1));
        dd.SetVector(T + "SkyColor", Vector4.one);
        dd.SetVector(T + "EquatorColor", Vector4.one);
        dd.SetVector(T + "GroundColor", new Vector4(1, 1, 1, 0));
        int relocate = dd.FindKernel("CSRelocateActiveProbes");
        dd.SetBuffer(relocate, T + "ActiveProbeIndices", ids);
        dd.SetBuffer(relocate, T + "VoxelBits", occ);
        dd.SetBuffer(relocate, T + "ProbeStatesRW", states);
        int blend = dd.FindKernel("CSBlendIrradianceAndRelocate");
        dd.SetBuffer(blend, T + "ActiveProbeIndices", ids);
        dd.SetBuffer(blend, T + "VoxelBits", occ);
        dd.SetBuffer(blend, T + "RayResultsRO", rays);
        dd.SetBuffer(blend, T + "ProbeStatesRW", states);
        dd.SetTexture(blend, T + "IrradianceAtlasRW", irr);
        Fill(irr, Color.black);
        dd.Dispatch(relocate, 1, 1, 1);
        dd.Dispatch(k, 1, 1, 1);
        dd.Dispatch(blend, 1, 1, 1);
        dd.Dispatch(kd, 1, 1, 1);
        states.GetData(probes);
        Check(probes[31].w == 1.5f && probes[14].w == 10f, "Wake up only the requested slot");
        var lit = AsyncGPUReadback.Request(irr, 0, 31 * 8 + 3, 1, 3, 1, 0, 1, TextureFormat.RGBAFloat);
        lit.WaitForCompletion();
        Check(!lit.hasError, "Read first trace");
        float first = lit.GetData<Color>()[0].r;
        // Sky radiance is directionally masked below the horizon. Compare against
        // the same rays at zero retention rather than assuming a unit sky.
        ids.SetData(new[] { new BatchEntry { Index = 31, Retention = 0 } });
        Fill(irr, Color.white);
        dd.Dispatch(blend, 1, 1, 1);
        var reference = AsyncGPUReadback.Request(irr, 0, 31 * 8 + 3, 1, 3, 1, 0, 1, TextureFormat.RGBAFloat);
        reference.WaitForCompletion();
        Check(!reference.hasError, "Read reference trace");
        float baseline = reference.GetData<Color>()[0].r;
        Log($"first trace={first:G6}, zero retention={baseline:G6}");
        Check(first > .5f && first <= 1.001f && Mathf.Abs(first - baseline) < .001f, "First trace should ignore old history");

        // Hollow 1-voxel cavity classification & relocation: a probe inside an empty voxel enclosed
        // on all 6 cardinal sides must deactivate when relocation is disabled, and relocate out when enabled.
        Layout(
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1));
        dd.SetVector(T + "ProbeOrigin", new Vector4(.25f, .25f, .25f, 0));
        dd.SetInts(T + "ScrollOffset", 0, 0, 0, 0);
        ids.SetData(new[] { new BatchEntry { Index = 0, Retention = .95f } });
        Age(.25f);
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 0));
        dd.Dispatch(k, 1, 1, 1);
        dd.Dispatch(blend, 1, 1, 1);
        states.GetData(probes);
        Check(probes[0].w < 0f, "Enclosed hollow-cavity probe stayed active");
        Age(.25f);
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 1));
        dd.Dispatch(relocate, 1, 1, 1);
        states.GetData(probes);
        Check(new Vector3(probes[0].x, probes[0].y, probes[0].z).magnitude > .1f, "Enclosed hollow-cavity probe did not relocate");
        Log($"hollow cavity deactivate=ok relocateOffset=({probes[0].x:F2},{probes[0].y:F2},{probes[0].z:F2})");

        // Thin props cover the same 50 cm cells as the receiver without forming a
        // roof. Use the actual relocation, tracing, blending and final composite.
        const int count = 9 * 9 * 5;
        var active = new BatchEntry[count];
        int slot = 0;
        for (int y = 2; y <= 6; ++y)
        for (int z = 12; z <= 20; ++z)
        for (int x = 12; x <= 20; ++x)
            active[slot++] = new BatchEntry { Index = (uint)(x + 32 * (z + 32 * y)), Retention = .4f };
        var schedule = Buf(count, 8);
        var results = Buf(count * 64, 16);
        schedule.SetData(active);
        foreach (int kernel in new[] { relocate, k, blend, kd })
            dd.SetBuffer(kernel, T + "ActiveProbeIndices", schedule);
        dd.SetBuffer(k, T + "RayResultsRW", results);
        dd.SetBuffer(blend, T + "RayResultsRO", results);
        dd.SetBuffer(kd, T + "RayResultsRO", results);
        dd.SetInts(T + "ScrollOffset", 0, 0, 0, 0);
        dd.SetInts(T + "BatchParams", 0, count, 48, 0);
        dd.SetVector(T + "SkyColor", new Vector4(.2f, .3f, .45f, 1));
        dd.SetVector(T + "EquatorColor", new Vector4(.15f, .2f, .25f, 1.5f));
        dd.SetVector(T + "GroundColor", new Vector4(.09f, .09f, .09f, .72f));
        dd.SetVector(T + "SunDirIntensity", new Vector4(.6f, .8f, 0, 1.25f));
        dd.SetVector(T + "SunColor", new Vector4(1, .62f, .3f, 1));
        grid = new Vector4(-16 + .0037f, -8 + .08f, -16 + .0037f, .5f);
        dd.SetVector(T + "GridOriginSize", grid);
        mat.SetVector(T + "GridOriginSize", grid);
        Tex("_CameraGBufferTexture2", new Color(.5f, 1f, .5f, 1));
        Tex("_CameraGBufferTexture0", new Color(.5f, .5f, .5f, 1));
        Tex(T + "SceneCopy", new Color(.3f, .3f, .3f, 1));
        Tex(T + "GBufferAmbientCopy", new Color(.1f, .1f, .1f, 1));
        var ground = RT(128, 128);
        Color[] Area(float height, int debug)
        {
            var M = Matrix4x4.zero;
            M.m00 = M.m21 = 2.99f;
            M.m13 = height;
            M.m33 = 1;
            mat.SetMatrix(T + "InvViewProj", M);
            mat.SetVector(T + "DebugParams", new Vector4(debug, 1, 1, 0));
            mat.SetVector(T + "CompositeParams", new Vector4(1, .85f, .22f, .16f));
            var cmd = new CommandBuffer();
            cmd.SetRenderTarget(ground);
            cmd.ClearRenderTarget(false, true, Color.black);
            cmd.SetGlobalVector("_ProjectionParams", new Vector4(1, .1f, 100, .01f));
            cmd.SetGlobalVector("_WorldSpaceCameraPos", new Vector4(0, 10, -2, 1));
            cmd.DrawProcedural(Matrix4x4.identity, mat, 3, MeshTopology.Triangles, 6, 1);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            var readback = AsyncGPUReadback.Request(ground, 0, TextureFormat.RGBAFloat);
            readback.WaitForCompletion();
            if (readback.hasError) throw new Exception("Area readback failed");
            return readback.GetData<Color>().ToArray();
        }

        // Verify 5-tap depth-reconstructed N_geo ignores heavily tilted normal maps on flat geometry.
        Tex("_CameraGBufferTexture2", new Color(.95f, .65f, .5f, 1));
        var geoFromFlat = Area(0f, 5);
        int badGeoNormals = 0;
        for (int i = 0; i < geoFromFlat.Length; ++i)
            if (geoFromFlat[i].g < .99f || Mathf.Abs(geoFromFlat[i].r - .5f) > .01f) badGeoNormals++;
        Check(badGeoNormals == 0, $"N_geo leaked tilted normal map on {badGeoNormals} pixels");
        Tex("_CameraGBufferTexture2", new Color(.5f, 1f, .5f, 1));

        void Warm(float step)
        {
            Age(.25f);
            Fill(irr, Color.black);
            Fill(dist, new Color(3 * step, 9 * step * step, 0));
            var org = new Vector4((-16 + 0.5f) * step, (-3 + 0.5f) * step, (-16 + 0.5f) * step, 0);
            var spacing = new Vector4(step, step, step, step * 2.598f);
            dd.SetVector(T + "ProbeOrigin", org);
            dd.SetVector(T + "ProbeSpacing", spacing);
            mat.SetVector(T + "ProbeOrigin", org);
            mat.SetVector(T + "ProbeSpacing", spacing);
            for (int i = 0; i < 8; i++)
            {
                Matrix4x4 rot = Matrix4x4.Rotate(Quaternion.Euler(i * 39, i * 67, i * 91));
                for (int j = 0; j < 3; j++) dd.SetVector(T + "RayRotRow" + j, rot.GetRow(j));
                dd.Dispatch(relocate, (count + 63) / 64, 1, 1);
                dd.Dispatch(k, count, 1, 1);
                dd.Dispatch(blend, count, 1, 1);
                dd.Dispatch(kd, count, 1, 1);
            }
        }
        void Bed(int mode)
        {
            Layout();
            for (int x = 1; x < 64; ++x)
            for (int z = 1; z < 64; ++z)
            {
                SetCell(x, 15, z);
                if (mode == 1 && (x % 5 < 2) || mode == 2) SetCell(x, 16, z);
            }
            occ.SetData(bits);
            low.SetData(coarse);
            var solid = new uint[V];
            for (int i = 0; i < solid.Length; i++) solid[i] = 0x01808080;
            alb.SetData(solid);
        }
        foreach (float step in new[] { 1f, 2f })
        for (int mode = 0; mode <= 2; mode++)
        {
            Bed(mode);
            Warm(step);
            float height = mode == 2 ? .115f : 0f;
            var raw = Area(height, 1);
            var coverage = Area(height, 4);
            var geo = Area(height, 5);
            var final = Area(height, 0);
            int black = 0, unsupported = 0, badGeo = 0;
            Color mean = Color.clear;
            float diff = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i].r < .02f) black++;
                if (coverage[i].r < .1f) unsupported++;
                if (geo[i].g < .99f) badGeo++;
                float expected = .3f - .1f * .85f * coverage[i].r + raw[i].r * .5f;
                if (Mathf.Abs(final[i].r - expected) > .002f || !float.IsFinite(final[i].r))
                    throw new Exception($"Composite mismatch {i} {final[i].r} expected {expected}");
                diff += Mathf.Abs(final[i].r - .3f);
                mean += raw[i];
            }
            Check(black < raw.Length / 1000 && unsupported < raw.Length / 1000 && badGeo == 0,
                $"GI holes, step={step}, layout={mode}, black={black}, unsupported={unsupported}, badGeo={badGeo}");
            Log($"bed step={step} mode={mode} mean={mean / raw.Length} black={black} noSupport={unsupported} badGeo={badGeo} FinalDiff={diff / raw.Length:F4}");
        }

        // An additional solid layer represents a real roof. The open sky
        // must not be copied into a room without any light source.
        Bed(0);
        for (int x = 1; x < 64; ++x)
        for (int z = 1; z < 64; ++z)
        {
            SetCell(x, 20, z);
            SetCell(x, 21, z);
            if (x == 22 || x == 42 || z == 22 || z == 42)
                for (int y = 16; y < 20; ++y) SetCell(x, y, z);
        }
        occ.SetData(bits);
        low.SetData(coarse);
        Warm(1f);
        var closed = Area(0, 1);
        float brightest = 0;
        foreach (Color pixel in closed) brightest = Mathf.Max(brightest, pixel.b);
        Log($"control closed room max={brightest:G5}");
        Check(brightest < .005f, "Sky leaking into sealed room");

        // Continue in that sealed room. Extend the measurement from the
        // visible +X wall to a whole panel and trace all the way to the floor.
        var panel = new uint[V];
        for (int y = 16; y < 20; y++)
        for (int z = 23; z < 42; z++)
            panel[22 + X * (z + Z * y)] = measured;
        surfaceLight.SetData(panel);
        dd.SetVector(T + "BlendParams", new Vector4(1, .22f, .16f, 1));
        Warm(1f);
        var indirect = Area(0, 1);
        var composed = Area(0, 0);
        Color avgLight = Color.clear, avgFinal = Color.clear;
        for (int i = 0; i < closed.Length; i++)
        {
            avgLight += indirect[i];
            avgFinal += composed[i];
        }
        avgLight /= closed.Length;
        avgFinal /= closed.Length;
        Log($"wall in sealed room GI={avgLight} final={avgFinal}");
        Check(avgLight.r > .01f && avgLight.r > avgLight.b * 4f, "Missing warm wall bounce");
        Check(avgFinal.r > avgFinal.b + .005f, "Lost color in Final");
        surfaceLight.SetData(zero);
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 1));
        dd.SetInts(T + "BatchParams", 0, count, 48, 1);
        nl.SetData(new[] { new Vector4(-2f, 1f, 0, 6), new Vector4(5, 1, .2f, 1), point });
        Warm(1f);
        var torchOnly = Area(0, 1);
        Color avgTorch = Color.clear;
        foreach (var c in torchOnly) avgTorch += c;
        avgTorch /= closed.Length;
        Log($"wall lamp only GI={avgTorch}");
        Check(avgTorch.r > .02f && avgTorch.r > 2f * avgTorch.b, "Lost analytical torch bounce");

        // Same daylight and floor material, with and without a lit wall.
        // Require a real warm shift towards the wall, not a uniform sky boost.
        Bed(0);
        for (int y = 16; y < 24; ++y)
        for (int z = 20; z <= 44; ++z)
            SetCell(24, y, z);
        occ.SetData(bits);
        low.SetData(coarse);
        dd.SetInts(T + "BatchParams", 0, count, 48, 0);
        dd.SetVector(T + "SunColor", Vector4.zero);
        Warm(1f);
        var outdoor = Area(0, 0);
        var gold = new uint[V];
        for (int y = 16; y < 24; ++y)
        for (int z = 20; z <= 44; ++z)
            gold[24 + X * (z + Z * y)] = measured;
        surfaceLight.SetData(gold);
        dd.SetVector(T + "BlendParams", new Vector4(1, .22f, .16f, 1));
        Warm(1f);
        var withWall = Area(0, 0);
        Color nearGain = Color.clear, farGain = Color.clear;
        for (int y = 0; y < 128; ++y)
        for (int x = 0; x < 24; ++x)
        {
            int i = x + y * 128;
            nearGain += withWall[i] - outdoor[i];
            farGain += withWall[i + 104] - outdoor[i + 104];
        }
        nearGain /= 24 * 128;
        farGain /= 24 * 128;
        Log($"wall outdoors Final gain near={nearGain} far={farGain}");
        Check(nearGain.r > .01f && nearGain.r > nearGain.b * 3 && nearGain.r > farGain.r * 2, "Outdoor bounce too weak or non-local");
        dd.SetVector(T + "BlendParams", new Vector4(0, .22f, .16f, 1));
        dd.SetVector(T + "SunColor", new Vector4(1, .62f, .3f, 1));
        Warm(1f);
        var sunlit = Area(0, 0);
        Color sunGain = Color.clear;
        for (int y = 0; y < 128; ++y)
        for (int x = 0; x < 24; ++x)
            sunGain += sunlit[x + y * 128] - outdoor[x + y * 128];
        sunGain /= 24 * 128;
        Log($"wall sun only Final gain near={sunGain}");
        Check(sunGain.r > .005f && sunGain.r > sunGain.b * 2, "Missing analytical sunlight bounce");

        CameraBaseline();
        DiagnosticsCaptureChecks();
    }

    void DiagnosticsCaptureChecks()
    {
        Check(mat.shader.passCount >= 8, "Expected >= 8 shader passes including DIAG_CAPTURE");

        // 1. Verify Pass 7 DIAG_CAPTURE channels 0..5 & MaterialPropertyBlock override on Pass 3
        var gb0 = RT(16, 16); Fill(gb0, new Color(.2f, .4f, .6f, .8f));
        var gb1 = RT(16, 16); Fill(gb1, new Color(.1f, .2f, .3f, .5f));
        var gb2 = RT(16, 16); Fill(gb2, new Color(.5f, 1.0f, .5f, 1f));
        var amb = RT(16, 16); Fill(amb, new Color(.15f, .25f, .35f, .9f));
        var scn = RT(16, 16); Fill(scn, new Color(2.5f, 1.25f, .5f, 1f));
        var dep = RT(16, 16); Fill(dep, new Color(.5f, 0, 0, 1));
        var outRt = RT(16, 16);

        var diagMat = new Material(mat.shader);
        toDestroy.Add(diagMat);
        diagMat.SetTexture("_CameraGBufferTexture0", gb0);
        diagMat.SetTexture("_CameraGBufferTexture1", gb1);
        diagMat.SetTexture("_CameraGBufferTexture2", gb2);
        diagMat.SetTexture(T + "GBufferAmbientCopy", amb);
        diagMat.SetTexture(T + "SceneCopy", scn);
        diagMat.SetTexture("_CameraDepthTexture", dep);
        var invVP = Matrix4x4.zero;
        invVP.SetColumn(3, new Vector4(12.5f, 3.25f, -7.5f, 1f));
        diagMat.SetMatrix(T + "InvViewProj", invVP);
        diagMat.SetVector(T + "DebugParams", new Vector4(3f, 1f, 1f, 0f)); // Set material to Before=3

        Color RunDiag(int pass, string prop, Vector4 val, bool isFloat = false)
        {
            var mpb = new MaterialPropertyBlock();
            if (isFloat) mpb.SetFloat(prop, val.x);
            else mpb.SetVector(prop, val);
            var cmd = new CommandBuffer();
            cmd.SetRenderTarget(outRt);
            cmd.ClearRenderTarget(false, true, Color.black);
            cmd.SetGlobalVector("_ProjectionParams", new Vector4(1, .1f, 100, .01f));
            cmd.SetGlobalVector("_WorldSpaceCameraPos", new Vector4(12.5f, 10f, -7.5f, 1f));
            cmd.DrawProcedural(Matrix4x4.identity, diagMat, pass, MeshTopology.Triangles, 6, 1, mpb);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            var req = AsyncGPUReadback.Request(outRt, 0, TextureFormat.RGBAFloat);
            req.WaitForCompletion();
            Check(!req.hasError, "Diag readback failed");
            return req.GetData<Color>()[8 * 16 + 8];
        }

        Color c0 = RunDiag(7, T + "DiagChannel", new Vector4(0, 0, 0, 0), true);
        Color c1 = RunDiag(7, T + "DiagChannel", new Vector4(1, 0, 0, 0), true);
        Color c2 = RunDiag(7, T + "DiagChannel", new Vector4(2, 0, 0, 0), true);
        Color c3 = RunDiag(7, T + "DiagChannel", new Vector4(3, 0, 0, 0), true);
        Color c4 = RunDiag(7, T + "DiagChannel", new Vector4(4, 0, 0, 0), true);
        Color c5 = RunDiag(7, T + "DiagChannel", new Vector4(5, 0, 0, 0), true);
        Color cGeo = RunDiag(3, T + "DebugParams", new Vector4(5f, 1f, 1f, 0f), false);

        Log($"diag ch0={c0} ch4={c4} ch5={c5} mpbGeo={cGeo}");
        Check(Mathf.Abs(c0.r - .2f) < .01f && Mathf.Abs(c0.a - .8f) < .01f, "DIAG_CAPTURE ch0 mismatch");
        Check(Mathf.Abs(c1.r - .1f) < .01f && Mathf.Abs(c1.a - .5f) < .01f, "DIAG_CAPTURE ch1 mismatch");
        Check(Mathf.Abs(c2.g - 1.0f) < .01f, "DIAG_CAPTURE ch2 mismatch");
        Check(Mathf.Abs(c3.b - .35f) < .01f && Mathf.Abs(c3.a - .9f) < .01f, "DIAG_CAPTURE ch3 mismatch");
        Check(Mathf.Abs(c4.r - 2.5f) < .01f && Mathf.Abs(c4.g - 1.25f) < .01f, "DIAG_CAPTURE ch4 HDR mismatch");
        Check(Mathf.Abs(c5.r - 12.5f) < .01f && Mathf.Abs(c5.g - 3.25f) < .01f && Mathf.Abs(c5.b + 7.5f) < .01f && Mathf.Abs(c5.a - .5f) < .01f, "DIAG_CAPTURE ch5 WorldDepth mismatch");
        // MPB must override material's Before=3 to GeoNormal=5 (+Y -> (0.5, 1.0, 0.5)) instead of SceneCopy (2.5, 1.25, 0.5)
        Check(Mathf.Abs(cGeo.r - .5f) < .02f && Mathf.Abs(cGeo.g - 1.0f) < .02f && Mathf.Abs(cGeo.b - .5f) < .02f, "MPB DebugParams override on Pass 3 failed");

        // 2. Verify D3D11 atlas tile orientation for Blit+ReadPixels and CopyTexture+Blit+ReadPixels
        // Clear whole irr atlas to black, then use CSClearProbes to write distinct sky/equator to a known probe at ty=2, tx=1 (probeIdx = 2 * 128 + 1 = 257)
        Fill(irr, Color.black);
        var atlasFloat = RT(irr.width, irr.height, RenderTextureFormat.ARGBFloat);
        var copyRt = RT(64, 8, irr.format);
        var copyFloat = RT(64, 8, RenderTextureFormat.ARGBFloat);
        var prevActive = RenderTexture.active;
        var texFull = new Texture2D(irr.width, irr.height, TextureFormat.RGBAFloat, false, true);
        var texTile = new Texture2D(64, 8, TextureFormat.RGBAFloat, false, true);
        toDestroy.Add(texFull);
        toDestroy.Add(texTile);
        try
        {
            // Fill only top-row ty=0 vs bottom-row via CSClearProbes on full atlas (writes pow(0.6, 0.2) ~= 0.903 to all active probes)
            // First test CopyTexture + Blit orientation with a clear sentinel at tile (tx=1, ty=2) via SetRenderTarget + GL.Viewport
            int ty = 2, tx = 1;
            int expectedY = SystemInfo.graphicsUVStartsAtTop ? (irr.height - (ty + 1) * 8) : (ty * 8);
            // Write sentinel via compute: CSClearProbes writes probeIdx 257 (tx=1, ty=2) to UAV[tx*8..+7, ty*8..+7]
            int kClear = dd.FindKernel("CSClearProbes");
            dd.SetInts(T + "ProbeGridDim", 32, 10, 32, P);
            dd.SetInts(T + "AtlasLayout", 128, 80, 0, 0);
            dd.SetInts(T + "ScrollOffset", 0, 0, 0, 0);
            // Preserve all except gridCoord=(1,0,8) -> probeIdx = 1 + 8*32 = 257 (tx=1, ty=2)!
            // Actually clear ALL with fullReset=-1 and distinct EquatorColor=(0.5, 0.25, 0.125), then overwrite ty=0..1 with black via CopyTexture?
            // Simpler: preserveMin=(0,0,0), preserveMax=(32,10,32) with x<1 preserved? No: clear only outside preserveMin..preserveMax:
            // Set preserveMin=(0,1,0), preserveMax=(32,10,32) -> clears ONLY y==0 (probeIdx 0..1023 -> ty=0..7), leaves y>=1 (ty>=8) BLACK!
            dd.SetInts(T + "ClearScrollMin", 0, 1, 0, 0);
            dd.SetInts(T + "ClearScrollMax", 32, 10, 32, 0);
            dd.SetVector(T + "EquatorColor", new Vector4(0.5f, 0.25f, 0.125f, 1f));
            dd.SetBuffer(kClear, T + "CoarseGrid", low);
            dd.SetBuffer(kClear, T + "ProbeStatesRW", states);
            dd.SetTexture(kClear, T + "IrradianceAtlasRW", irr);
            dd.SetTexture(kClear, T + "DistanceAtlasRW", dist);
            dd.Dispatch(kClear, (P + 63) / 64, 1, 1);

            Graphics.Blit(irr, atlasFloat);
            RenderTexture.active = atlasFloat;
            texFull.ReadPixels(new Rect(0, 0, irr.width, irr.height), 0, 0, false);
            texFull.Apply(false, false);
            Color atFlipY = texFull.GetPixel(tx * 8 + 4, expectedY + 4);
            Color atRawY = texFull.GetPixel(tx * 8 + 4, ty * 8 + 4);

            Graphics.CopyTexture(irr, 0, 0, tx * 8, expectedY, 8, 8, copyRt, 0, 0, 0, 0);
            Graphics.Blit(copyRt, copyFloat);
            RenderTexture.active = copyFloat;
            texTile.ReadPixels(new Rect(0, 0, 64, 8), 0, 0, false);
            texTile.Apply(false, false);
            Color atCopyFlip = texTile.GetPixel(4, 4);

            Graphics.CopyTexture(irr, 0, 0, tx * 8, ty * 8, 8, 8, copyRt, 0, 0, 8, 0);
            Graphics.Blit(copyRt, copyFloat);
            RenderTexture.active = copyFloat;
            texTile.ReadPixels(new Rect(0, 0, 64, 8), 0, 0, false);
            texTile.Apply(false, false);
            Color atCopyRaw = texTile.GetPixel(12, 4);

            Log($"atlas orient uvTop={SystemInfo.graphicsUVStartsAtTop} fullFlip={atFlipY} fullRaw={atRawY} copyFlip={atCopyFlip} copyRaw={atCopyRaw}");
            Check(atRawY.r > 0.5f && atFlipY.r < 0.01f, "Full atlas Blit+ReadPixels Y-orientation mismatch (expected RawY > 0.5)");
            Check(atCopyRaw.r > 0.5f && atCopyFlip.r < 0.01f, "CopyTexture+Blit+ReadPixels Y-orientation mismatch (expected CopyRaw > 0.5)");
        }
        finally
        {
            RenderTexture.active = prevActive;
        }
    }

    void CameraBaseline()
    {
        // Exercise real CameraEvent ordering and the lifetime of the HDR baseline
        // across command buffers. No material-local texture overrides.
        var go = new GameObject("DDGI camera test");
        var camera = go.AddComponent<Camera>();
        camera.enabled = false;
        camera.renderingPath = RenderingPath.DeferredShading;
        camera.allowMSAA = false;
        camera.allowHDR = true;
        camera.cullingMask = 0;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.targetTexture = RT(64, 64, RenderTextureFormat.ARGBHalf);
        var copy = RT(16, 16, RenderTextureFormat.ARGBHalf);
        var capture = new Material(mat.shader);
        toDestroy.Add(capture);
        capture.SetVector(T + "FeedbackParams", new Vector4(0, 0, 64, 64));
        var before = new CommandBuffer();
        var after = new CommandBuffer();
        var preDirect = RT(16, 16, RenderTextureFormat.ARGBHalf);
        try
        {
            before.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            before.ClearRenderTarget(false, true, new Color(1.25f, .75f, .0625f, 1));
            before.SetGlobalTexture(Shader.PropertyToID(T + "PreDirectSource"), BuiltinRenderTextureType.CameraTarget);
            before.SetRenderTarget(preDirect);
            before.DrawProcedural(Matrix4x4.identity, capture, 6, MeshTopology.Triangles, 6, 1);
            before.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            after.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            after.ClearRenderTarget(false, true, Color.black);
            after.Blit(preDirect, copy);
            camera.AddCommandBuffer(CameraEvent.BeforeLighting, before);
            camera.AddCommandBuffer(CameraEvent.AfterFinalPass, after);
            camera.Render();
            var req = AsyncGPUReadback.Request(copy, 0, TextureFormat.RGBAFloat);
            req.WaitForCompletion();
            Check(!req.hasError, "Camera baseline readback");
            var rgb = req.GetData<Color>()[0];
            Log($"control camera path={camera.actualRenderingPath} before lighting={rgb}");
            Check(Mathf.Abs(rgb.r - 1.25f) < .01f && Mathf.Abs(rgb.g - .75f) < .01f, "Camera lost reflections baseline");
        }
        finally
        {
            camera.RemoveAllCommandBuffers();
            camera.targetTexture = null;
            before.Release();
            after.Release();
            Object.DestroyImmediate(go);
        }
    }
}

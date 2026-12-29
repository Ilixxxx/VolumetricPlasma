using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace VolumetricPlasma
{
    public static class PlasmaAssets
    {
        public static AssetBundle Bundle { get; private set; }
        public static Shader WindwardCaptureShader { get; private set; }
        public static Shader RaymarchShader { get; private set; }
        public static Shader ReentryTrailShader { get; private set; }
        public static ComputeShader NoiseGenCompute { get; private set; }
        public static ComputeShader FlowFieldCompute { get; private set; }
        public static RenderTexture NoiseVol3D { get; private set; }
        public static Mesh UnitCubeMesh { get; private set; }
        public static Texture2D ToolbarIcon { get; private set; }

        public static bool IsReady { get; private set; }
        public static string LastError { get; private set; }

        public static bool EnsureLoaded()
        {
            if (ToolbarIcon == null)
                ToolbarIcon = CreateProceduralIcon();

            if (IsReady)
                return true;

            try
            {
                string pluginDir = Path.GetDirectoryName(typeof(PlasmaAssets).Assembly.Location);
                string modRoot = Directory.GetParent(pluginDir).FullName;
                string bundlePath = Path.Combine(modRoot, "Shaders", "VolumetricPlasma.bundle");

                if (!File.Exists(bundlePath))
                {
                    LastError = $"Shader bundle not found at: {bundlePath}";
                    Debug.LogError($"[VolumetricPlasma] {LastError}");
                    return false;
                }

                if (!SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures)
                {
                    LastError = "GPU/graphics API does not support Compute Shaders or 3D Textures (DX11 required).";
                    Debug.LogError($"[VolumetricPlasma] {LastError}");
                    return false;
                }

                Bundle = AssetBundle.LoadFromFile(bundlePath);
                if (Bundle == null)
                {
                    LastError = $"Failed to load Unity AssetBundle: {bundlePath}";
                    Debug.LogError($"[VolumetricPlasma] {LastError}");
                    return false;
                }

                foreach (var sh in Bundle.LoadAllAssets<Shader>())
                {
                    Debug.Log($"[VolumetricPlasma] Loaded Shader: {sh.name} (isSupported={sh.isSupported})");
                    if (sh.name.IndexOf("WindwardCapture", StringComparison.OrdinalIgnoreCase) >= 0)
                        WindwardCaptureShader = sh;
                    else if (sh.name.IndexOf("Raymarch", StringComparison.OrdinalIgnoreCase) >= 0)
                        RaymarchShader = sh;
                    else if (sh.name.IndexOf("ReentryTrail", StringComparison.OrdinalIgnoreCase) >= 0)
                        ReentryTrailShader = sh;
                }

                foreach (var cs in Bundle.LoadAllAssets<ComputeShader>())
                {
                    Debug.Log($"[VolumetricPlasma] Loaded ComputeShader: {cs.name}");
                    if (cs.name.IndexOf("NoiseGen", StringComparison.OrdinalIgnoreCase) >= 0)
                        NoiseGenCompute = cs;
                    else if (cs.name.IndexOf("HypersonicFlowField", StringComparison.OrdinalIgnoreCase) >= 0)
                        FlowFieldCompute = cs;
                }

                if (WindwardCaptureShader == null || RaymarchShader == null || ReentryTrailShader == null ||
                    NoiseGenCompute == null || FlowFieldCompute == null)
                {
                    LastError = "Missing one or more shaders inside VolumetricPlasma.bundle";
                    Debug.LogError($"[VolumetricPlasma] {LastError}");
                    return false;
                }

                UnitCubeMesh = CreateUnitCubeMesh();
                NoiseVol3D = BakeNoiseVolume3D(64);

                IsReady = true;
                LastError = null;
                Debug.Log("[VolumetricPlasma] All volumetric shaders, compute kernels, and 3D noise volume initialized successfully!");
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogError($"[VolumetricPlasma] Exception while loading assets: {ex}");
                return false;
            }
        }

        private static RenderTexture BakeNoiseVolume3D(int dim)
        {
            var rt = new RenderTexture(dim, dim, 0, RenderTextureFormat.ARGBHalf)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = dim,
                enableRandomWrite = true,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                useMipMap = false,
                name = "VolumetricPlasma_Noise3D"
            };
            rt.Create();

            int kernel = NoiseGenCompute.FindKernel("GenerateNoise3D");
            NoiseGenCompute.SetVector("_NoiseParams", new Vector4(dim, 0f, 0f, 0f));
            NoiseGenCompute.SetTexture(kernel, "_OutNoise3D", rt);
            int groups = Mathf.CeilToInt(dim / 4f);
            NoiseGenCompute.Dispatch(kernel, groups, groups, groups);
            return rt;
        }

        private static Mesh CreateUnitCubeMesh()
        {
            var mesh = new Mesh { name = "VolumetricPlasma_UnitCube" };
            Vector3[] verts =
            {
                new Vector3(-0.5f, -0.5f, -0.5f),
                new Vector3( 0.5f, -0.5f, -0.5f),
                new Vector3( 0.5f,  0.5f, -0.5f),
                new Vector3(-0.5f,  0.5f, -0.5f),
                new Vector3(-0.5f, -0.5f,  0.5f),
                new Vector3( 0.5f, -0.5f,  0.5f),
                new Vector3( 0.5f,  0.5f,  0.5f),
                new Vector3(-0.5f,  0.5f,  0.5f),
            };
            // Outward-facing clockwise winding (Unity standard) so Cull Front renders interior/back faces
            int[] tris =
            {
                0, 2, 1, 0, 3, 2, // -Z
                4, 5, 6, 4, 6, 7, // +Z
                0, 1, 5, 0, 5, 4, // -Y
                3, 7, 6, 3, 6, 2, // +Y
                0, 4, 7, 0, 7, 3, // -X
                1, 2, 6, 1, 6, 5, // +X
            };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D CreateProceduralIcon()
        {
            const int s = 38;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float u = (x + 0.5f) / s * 2f - 1f;
                    float v = (y + 0.5f) / s * 2f - 1f;
                    // Stylized Starship bow-shock arc in magenta -> white-gold
                    float arc = Mathf.Abs(u + 0.25f - v * v * 0.65f);
                    float glow = Mathf.Exp(-arc * 5.2f) * Mathf.Clamp01(1.1f - Mathf.Sqrt(u * u + v * v));
                    float core = Mathf.Exp(-arc * 18.0f) * Mathf.Clamp01(1.0f - Mathf.Abs(v) * 1.15f);
                    float wake = Mathf.Exp(-Mathf.Abs(v) * 2.4f) * Mathf.Clamp01((u + 0.3f) * 1.2f) * Mathf.Clamp01(1f - u);
                    Color c = new Color(0.06f, 0.04f, 0.12f, 0.9f);
                    c += new Color(0.95f, 0.25f, 0.85f, 0f) * (glow * 0.9f + wake * 0.55f);
                    c += new Color(1.0f, 0.82f, 0.45f, 0f) * (core * 1.2f);
                    c.a = Mathf.Clamp01(0.25f + glow + wake * 0.6f);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            return tex;
        }

        public static void DisposeAll()
        {
            if (NoiseVol3D != null) { NoiseVol3D.Release(); UnityEngine.Object.Destroy(NoiseVol3D); NoiseVol3D = null; }
            if (UnitCubeMesh != null) { UnityEngine.Object.Destroy(UnitCubeMesh); UnitCubeMesh = null; }
            if (ToolbarIcon != null) { UnityEngine.Object.Destroy(ToolbarIcon); ToolbarIcon = null; }
            if (Bundle != null) { Bundle.Unload(true); Bundle = null; }
            IsReady = false;
        }
    }
}

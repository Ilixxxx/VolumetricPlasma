using System;
using UnityEngine;

namespace VolumetricPlasma
{
    /// <summary>
    /// Provides real-time dual-zone plasma illumination on Starship's stainless steel hull
    /// (warm windward amber/pink + cool leeward magenta/cobalt, matching Flights 3, 5, 11, 14!)
    /// AND molten ablation sparks streaming off windward chines & flap hinges (Flights 4 & 6!).
    /// </summary>
    public class PlasmaLightAndSparks : IDisposable
    {
        private GameObject _rootGO;
        private Light _windwardLight;
        private Light _leewardLight;
        private ParticleSystem _sparkPS;
        private Material _sparkMat;
        private float _sparkAccum;
        private float _smoothIntensity;

        public PlasmaLightAndSparks()
        {
            _rootGO = new GameObject("VolumetricPlasma_LightAndSparks");
            UnityEngine.Object.DontDestroyOnLoad(_rootGO);

            // 1. Windward Stagnation / Bow-Shock Light (warm pink -> blinding amber-gold)
            var windGO = new GameObject("VP_WindwardLight");
            windGO.transform.SetParent(_rootGO.transform, false);
            _windwardLight = windGO.AddComponent<Light>();
            _windwardLight.type = LightType.Point;
            _windwardLight.shadows = LightShadows.None;
            _windwardLight.cullingMask = (1 << 0) | (1 << 15) | (1 << 19); // Vessel local space layers
            _windwardLight.enabled = false;

            // 2. Leeward Wake Fill Light (neon magenta -> electric cobalt-violet on bare stainless steel!)
            var leeGO = new GameObject("VP_LeewardLight");
            leeGO.transform.SetParent(_rootGO.transform, false);
            _leewardLight = leeGO.AddComponent<Light>();
            _leewardLight.type = LightType.Point;
            _leewardLight.shadows = LightShadows.None;
            _leewardLight.cullingMask = (1 << 0) | (1 << 15) | (1 << 19);
            _leewardLight.enabled = false;

            // 3. Ablation Sparks & Molten Slag Particle System
            var sparkGO = new GameObject("VP_AblationSparks");
            sparkGO.transform.SetParent(_rootGO.transform, false);
            _sparkPS = sparkGO.AddComponent<ParticleSystem>();
            var main = _sparkPS.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 450;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.14f, 0.42f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.022f, 0.065f);
            main.startSpeed = 0f;

            var emission = _sparkPS.emission;
            emission.enabled = false; // We emit explicitly from live vessel chines & hot flap hinges!

            var colOverLife = _sparkPS.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] {
                    new GradientColorKey(new Color(1.0f, 0.96f, 0.82f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.56f, 0.14f), 0.45f),
                    new GradientColorKey(new Color(0.85f, 0.18f, 0.05f), 1.0f)
                },
                new[] {
                    new GradientAlphaKey(1.0f, 0.0f),
                    new GradientAlphaKey(0.85f, 0.6f),
                    new GradientAlphaKey(0.0f, 1.0f)
                }
            );
            colOverLife.color = grad;

            var psRend = sparkGO.GetComponent<ParticleSystemRenderer>();
            psRend.renderMode = ParticleSystemRenderMode.Stretch;
            psRend.velocityScale = 0.028f;
            psRend.lengthScale = 2.6f;

            Shader sh = Shader.Find("Particles/Additive")
                     ?? Shader.Find("Legacy Shaders/Particles/Additive")
                     ?? Shader.Find("KSP/Particles/Additive");
            if (sh != null)
            {
                _sparkMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                _sparkMat.mainTexture = CreateSoftSparkTexture();
                psRend.sharedMaterial = _sparkMat;
            }
            _sparkPS.Play();
        }

        private static Texture2D CreateSoftSparkTexture()
        {
            const int s = 32;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float dx = (x + 0.5f) / s * 2f - 1f;
                    float dy = (y + 0.5f) / s * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Exp(-d * d * 5.0f) * Mathf.Clamp01(1f - d);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            tex.Apply();
            return tex;
        }

        public void Update(PlasmaRenderer renderer, ReentryState state, PlasmaSettings settings, AtmospherePalette palette)
        {
            float targetInt = (state.Active && renderer != null) ? state.MasterIntensity : 0f;
            _smoothIntensity = Mathf.Lerp(_smoothIntensity, targetInt, Mathf.Clamp01(Time.deltaTime * 6f));

            if (_smoothIntensity <= 0.01f || renderer == null || palette == null)
            {
                if (_windwardLight != null) _windwardLight.enabled = false;
                if (_leewardLight != null) _leewardLight.enabled = false;
                return;
            }

            settings.GetPresetModifiers(out float cobaltVsMagenta, out float hingeCyanBoost, out _, out float sparkMult, out _, out Color ablatCol, out bool overrideAblat);

            float phase = state.RegimePhase;
            float intensity = _smoothIntensity;
            float rLat = Mathf.Max(renderer.VesselLateralRadius, 2.5f);
            float rAx  = Mathf.Max(renderer.VesselAxialHalfDepth, 2.5f);

            // --- Update Dual-Zone Hull Lights (smooth, non-strobing) ---
            bool useLights = settings.HullLightIntensity > 0.01f && intensity > 0.02f;
            _windwardLight.enabled = useLights;
            _leewardLight.enabled = useLights;

            if (useLights)
            {
                _windwardLight.transform.position = renderer.VesselCenterWorld - renderer.FlowDir * (rAx + rLat * 0.70f);
                _windwardLight.range = Mathf.Max(rLat * 6.0f, 45f);

                // Match ultra-smooth 4-stage progression: Extended Red -> Pink/Violet -> Blended Yellow+Blue -> Warm Gold
                float tRedToPink     = Mathf.SmoothStep(0.26f, 0.54f, phase);
                float tPinkToYelBlue = Mathf.SmoothStep(0.50f, 0.76f, phase);
                float tYelBlueToGold = Mathf.SmoothStep(0.76f, 0.98f, phase);

                Color f15Yellow = new Color(0.96f, 0.72f, 0.22f, 1f);
                Color f15Blue   = new Color(0.28f, 0.54f, 0.84f, 1f);

                Color windCol = Color.Lerp(palette.ColOnset, palette.ColSheathMagenta, tRedToPink);
                windCol = Color.Lerp(windCol, f15Yellow, tPinkToYelBlue);
                windCol = Color.Lerp(windCol, palette.ColSheathAmber, tYelBlueToGold);
                _windwardLight.color = windCol;
                _windwardLight.intensity = intensity * settings.HullLightIntensity * 2.1f;

                _leewardLight.transform.position = renderer.VesselCenterWorld + renderer.FlowDir * (rAx + rLat * 0.75f);
                _leewardLight.range = Mathf.Max(rLat * 6.0f, 45f);

                Color vioOuter = Color.Lerp(palette.ColSheathMagenta, palette.ColSheathCobalt, 0.45f + cobaltVsMagenta * 0.45f);
                Color leeCol = Color.Lerp(palette.ColOnset, vioOuter, tRedToPink);
                leeCol = Color.Lerp(leeCol, f15Blue, tPinkToYelBlue);
                leeCol = Color.Lerp(leeCol, palette.ColShearWarm, tYelBlueToGold);
                _leewardLight.color = leeCol;
                _leewardLight.intensity = intensity * settings.HullLightIntensity * 1.40f;
            }

            // --- Emit Molten Ablation Sparks from Chine & Flap Hinges ---
            float sparkRate = state.SparkRate * settings.SparkIntensity * sparkMult * 130f;
            if (sparkRate > 1f)
            {
                _sparkAccum += sparkRate * Time.deltaTime;
                int emitCount = Mathf.Min((int)_sparkAccum, 18);
                _sparkAccum -= emitCount;

                for (int i = 0; i < emitCount; i++)
                {
                    Vector3 spawnPos;
                    bool fromFlap = renderer.HotFlapWorldPositions.Count > 0 && UnityEngine.Random.value < 0.68f;
                    if (fromFlap)
                    {
                        Vector3 fp = renderer.HotFlapWorldPositions[UnityEngine.Random.Range(0, renderer.HotFlapWorldPositions.Count)];
                        spawnPos = fp + UnityEngine.Random.insideUnitSphere * (rLat * 0.14f);
                    }
                    else
                    {
                        float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                        float hx = Mathf.Max(renderer.VesselHalfX, 1.5f);
                        float hy = Mathf.Max(renderer.VesselHalfY, 1.5f);
                        float radFrac = UnityEngine.Random.Range(0.75f, 1.02f);
                        spawnPos = renderer.VesselCenterWorld
                                 + (renderer.FlowRight * (Mathf.Cos(ang) * hx) + renderer.FlowUp * (Mathf.Sin(ang) * hy)) * radFrac
                                 - renderer.FlowDir * (rAx * UnityEngine.Random.Range(0.15f, 0.75f));
                    }

                    // Shoot downstream along flowDir with slight outward scatter
                    Vector3 vel = renderer.FlowDir * UnityEngine.Random.Range(45f, 115f)
                                + (renderer.FlowRight * UnityEngine.Random.Range(-1f, 1f) + renderer.FlowUp * UnityEngine.Random.Range(-1f, 1f)) * UnityEngine.Random.Range(4f, 18f);

                    bool cyanFlash = fromFlap && UnityEngine.Random.value < (0.14f * hingeCyanBoost);
                    Color sparkCol = cyanFlash
                        ? (overrideAblat ? ablatCol : palette.ColAblationSpec)
                        : Color.Lerp(new Color(1.0f, 0.95f, 0.78f), new Color(1.0f, 0.62f, 0.18f), UnityEngine.Random.value);

                    var ep = new ParticleSystem.EmitParams
                    {
                        position = spawnPos,
                        velocity = vel,
                        startColor = sparkCol,
                        startSize = UnityEngine.Random.Range(0.022f, 0.065f) * Mathf.Clamp(rLat / 5f, 0.6f, 1.8f),
                        startLifetime = UnityEngine.Random.Range(0.14f, 0.42f)
                    };
                    _sparkPS.Emit(ep, 1);
                }
            }
        }

        public void Dispose()
        {
            if (_sparkMat != null) UnityEngine.Object.Destroy(_sparkMat);
            if (_rootGO != null) UnityEngine.Object.Destroy(_rootGO);
            _rootGO = null;
        }
    }
}

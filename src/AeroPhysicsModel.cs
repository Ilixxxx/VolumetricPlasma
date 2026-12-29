using System;
using UnityEngine;

namespace VolumetricPlasma
{
    public struct ReentryState
    {
        public bool Active;
        public Vector3 FlowDirWorld;       // Direction airflow travels (upstream -> downstream = -velDir)
        public float MasterIntensity;      // Overall plasma radiance [0..1.5]
        public float RegimePhase;          // 0=onset(98km), 0.35=magenta(78km), 0.68=peakGold(60km), 0.95=late(42km)
        public float MachNorm;             // Normalized hypersonic Mach [0..1]
        public float DensityNorm;          // Normalized atmospheric density [0..1]
        public float BowStandoff;          // Normalized Billig bow shock standoff in volume Z [0.018..0.090]
        public float MachSlope;            // Bow shock sweep-back slope [0.35..0.95]
        public float SheathWidth;          // Lateral sheath extent [0.16..0.38]
        public float WakeLength;           // Downstream wake extent [0.45..0.98]
        public float SparkRate;            // Normalized molten ablation spark intensity [0..1]
        public float EquivalentAltKm;      // Earth-equivalent altitude in km (for UI telemetry!)
        public float FlowSpeed;            // Advection speed for 3D noise
        public bool IsStarshipClass;       // True when SEP / Starship-like craft detected
    }

    public static class AeroPhysicsModel
    {
        /// <summary>
        /// Evaluates physical reentry plasma parameters normalized across ALL planetary scales
        /// (Stock Kerbin ~2.2km/s, KSRSS 2.5x ~3.8km/s, RSS Earth ~7.8km/s).
        /// </summary>
        public static ReentryState Evaluate(Vessel vessel, PlasmaSettings settings)
        {
            var st = new ReentryState();
            if (vessel == null || !settings.Enabled)
                return st;

            st.IsStarshipClass = DetectStarshipClass(vessel);

            // Live Reentry Simulator / Preview Mode (lets the player inspect all 10 Starship flights live!)
            if (settings.PreviewMode)
            {
                return EvaluatePreview(vessel, settings, st.IsStarshipClass);
            }

            CelestialBody body = vessel.mainBody;
            if (body == null || !body.atmosphere)
                return st;

            double alt = vessel.altitude;
            double atmoDepth = body.atmosphereDepth;
            if (alt > atmoDepth * 1.08 || alt < 0.0)
                return st;

            Vector3 srfVel = vessel.srf_velocity;
            float speed = srfVel.magnitude;
            if (speed < 180f)
                return st;

            // Atmospheric density (kg/m^3), works with both Stock & FAR/RSS
            float rho = (float)vessel.atmDensity;
            if (rho <= 1e-9f)
                return st;

            // Normalize speed against low-orbit velocity of this body so Stock Kerbin (~2.25 km/s),
            // KSRSS (~3.8 km/s), and RSS Earth (~7.8 km/s) ALL exhibit the full Starship spectral progression!
            double rOrbit = body.Radius + atmoDepth * 0.5;
            float vOrb = Mathf.Max(1500f, (float)Math.Sqrt(body.gravParameter / rOrbit));
            float vFrac = speed / vOrb; // ~0.95-1.05 on orbital entry, ~1.35 on lunar/interplanetary return!

            // Physical entry threshold: require hypersonic speed (vFrac > 0.24 OR Mach > 3.2)
            float mach = (float)vessel.mach;
            float hypersonicFactor = Mathf.Clamp01(Mathf.Max((vFrac - 0.22f) / 0.35f, (mach - 3.0f) / 4.5f));
            if (hypersonicFactor <= 0.001f)
                return st;

            // Normalized atmospheric stagnation heat flux: q_stag ~ sqrt(rho / rho_sea) * (v / vOrb)^3
            float rhoSea = Mathf.Max(0.05f, (float)body.atmDensityASL);
            float rhoRel = rho / rhoSea;

            // Upper-atmosphere rarefied ionization starts at rhoRel ~ 1e-6 (Earth ~98 km, Kerbin ~66 km)!
            // Peak heating occurs around rhoRel ~ 3e-4 .. 4e-3 (Earth ~65-52 km, Kerbin ~36-24 km)
            float logRho = Mathf.Log10(Mathf.Max(rhoRel, 1e-9f)); // -9 (vacuum) .. 0 (sea level)
            // Map logRho [-6.3 .. -1.6] -> [0 .. 1]
            float densityStage = Mathf.Clamp01((logRho + 6.3f) / 4.6f);

            // Stagnation radiative+convective flux indicator
            float fluxRaw = Mathf.Sqrt(rhoRel) * Mathf.Pow(Mathf.Max(vFrac, 0.01f), 3.1f) * 32.0f;
            // Very slow, gradual crimson-red entry onset across upper atmosphere (-6.6 -> -4.0 logRho)
            float ionGlow = Mathf.Pow(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((logRho + 6.6f) / 2.6f)), 1.40f) *
                            Mathf.Pow(Mathf.Clamp01((vFrac - 0.30f) / 0.65f), 1.5f);

            // Fade out cleanly once slowed below ~Mach 5 / vFrac < 0.28
            float slowFade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((vFrac - 0.24f) / 0.22f));

            float master = Mathf.Max(ionGlow * 0.78f, Mathf.Clamp01(fluxRaw * 1.12f)) * slowFade * hypersonicFactor;
            if (vFrac > 1.05f)
                master *= Mathf.Lerp(1.0f, 1.45f, Mathf.Clamp01((vFrac - 1.05f) / 0.45f));

            if (master <= 0.004f)
                return st;

            // Gentle power curve stretches early Red onset and makes all stage transitions smoother & slower
            float speedDrop = Mathf.Clamp01(1.0f - (vFrac - 0.30f) / 0.68f);
            float rawPhase = Mathf.Clamp01(densityStage * 0.60f + speedDrop * 0.46f);
            float regimePhase = Mathf.Pow(rawPhase, 1.16f);

            st.Active = true;
            st.FlowDirWorld = (-srfVel).normalized;
            st.MasterIntensity = Mathf.Clamp(master, 0f, 1.5f);
            st.RegimePhase = regimePhase;
            st.MachNorm = Mathf.Clamp01(vFrac);
            st.DensityNorm = densityStage;
            st.EquivalentAltKm = Mathf.Lerp(98f, 34f, regimePhase);

            // Physical Billig standoff: wide & diffuse in upper atmo, razor-tight at peak dynamic pressure!
            st.BowStandoff = Mathf.Lerp(0.082f, 0.022f, Mathf.Pow(densityStage, 0.75f)) / Mathf.Max(settings.ShockSharpness, 0.4f);
            // Hypersonic Mach cone sweep-back
            st.MachSlope = Mathf.Lerp(0.42f, 0.88f, st.MachNorm);
            // Wide fluffy violet/cobalt halo at high alt -> tighter intense golden-amber curtain -> thin late ribbon
            st.SheathWidth = Mathf.Lerp(0.36f, 0.16f, Mathf.SmoothStep(0.3f, 0.95f, regimePhase));
            st.WakeLength = Mathf.Lerp(0.92f, 0.48f, Mathf.SmoothStep(0.55f, 1.0f, regimePhase));

            // Sparks peak during high-thermal-stress mid-reentry (50-68 km eq.)
            float peakBell = Mathf.Sin(Mathf.Clamp01((regimePhase - 0.28f) / 0.62f) * Mathf.PI);
            st.SparkRate = Mathf.Clamp01(peakBell * master * (st.IsStarshipClass ? 1.25f : 0.85f));
            st.FlowSpeed = Mathf.Lerp(0.8f, 2.2f, st.MachNorm);

            return st;
        }

        public static void GetPreviewAltitudeRangeKm(Vessel vessel, out float minKm, out float maxKm)
        {
            double atmoDepthM = (vessel != null && vessel.mainBody != null && vessel.mainBody.atmosphere)
                ? vessel.mainBody.atmosphereDepth : 70000.0;
            float atmoKm = (float)(atmoDepthM / 1000.0);
            // Scales natively to current planet: Kerbin (~68 -> 18 km), KSRSS (~95 -> 25 km), RSS Earth (~102 -> 32 km)
            maxKm = Mathf.Clamp(atmoKm * 0.97f, 25f, 115f);
            minKm = Mathf.Clamp(atmoKm * 0.26f, 6f, 36f);
        }

        private static ReentryState EvaluatePreview(Vessel vessel, PlasmaSettings settings, bool isStarship)
        {
            GetPreviewAltitudeRangeKm(vessel, out float minKm, out float maxKm);
            float alt = Mathf.Clamp(settings.PreviewAltKm, minKm, maxKm);
            float phase = Mathf.Clamp01((maxKm - alt) / Mathf.Max(maxKm - minKm, 1f));

            // Slow, gradual entry onset so the initial Red phase fades in gracefully & lasts longer!
            float onsetRamp = Mathf.Pow(Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(phase / 0.24f)), 1.35f);
            float fadeRamp = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((1f - phase) / 0.14f));
            float intensity = Mathf.Clamp01(onsetRamp * fadeRamp * 1.15f);

            // Compute realistic belly-flop airflow direction relative to vessel!
            // In KSP, vessel.transform.up is nose-forward (+Y), vessel.transform.forward is ventral/dorsal depending on VAB orientation.
            // At AoA=60 deg belly-flop, air hits the belly + nose at 60 deg!
            Transform vt = vessel.ReferenceTransform;
            float aoaRad = settings.PreviewAoADeg * Mathf.Deg2Rad;
            Vector3 noseDir = vt.up;
            // In SEP / stock VAB orientation, heatshield belly typically faces -vt.forward (or +vt.forward depending on build)
            Vector3 bellyNormal = settings.PreviewBellyFlopDir ? -vt.forward : vt.forward;
            Vector3 simVelDir = (noseDir * Mathf.Cos(aoaRad) + bellyNormal * Mathf.Sin(aoaRad)).normalized;

            float machNorm = Mathf.Lerp(1.0f, 0.25f, Mathf.Pow(phase, 1.4f));
            float densityStage = Mathf.Clamp01(phase * 1.05f);

            return new ReentryState
            {
                Active = intensity > 0.01f,
                FlowDirWorld = -simVelDir,
                MasterIntensity = intensity,
                RegimePhase = phase,
                MachNorm = machNorm,
                DensityNorm = densityStage,
                BowStandoff = Mathf.Lerp(0.082f, 0.022f, Mathf.Pow(densityStage, 0.75f)) / Mathf.Max(settings.ShockSharpness, 0.4f),
                MachSlope = Mathf.Lerp(0.42f, 0.88f, machNorm),
                SheathWidth = Mathf.Lerp(0.36f, 0.16f, Mathf.SmoothStep(0.3f, 0.95f, phase)),
                WakeLength = Mathf.Lerp(0.92f, 0.48f, Mathf.SmoothStep(0.55f, 1.0f, phase)),
                SparkRate = Mathf.Sin(Mathf.Clamp01((phase - 0.25f) / 0.65f) * Mathf.PI) * intensity,
                EquivalentAltKm = alt,
                FlowSpeed = Mathf.Lerp(0.9f, 2.2f, machNorm),
                IsStarshipClass = isStarship
            };
        }

        public static bool DetectStarshipClass(Vessel vessel)
        {
            if (vessel == null || vessel.parts == null) return false;
            int flapCount = 0;
            foreach (Part p in vessel.parts)
            {
                if (p == null) continue;
                string n = p.name;
                if (n.IndexOf("SEP_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Starship", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("S20", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("BFR", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                if (n.IndexOf("Flap", StringComparison.OrdinalIgnoreCase) >= 0)
                    flapCount++;
            }
            return flapCount >= 2;
        }

        public static bool IsFlapOrHotEdgePart(Part part)
        {
            if (part == null) return false;
            string n = part.name;
            if (n.IndexOf("Flap", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("AFT_LEFT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("AFT_RIGHT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("FWD_LEFT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("FWD_RIGHT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("GRIDFIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Canard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Elevon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Nose", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return part.FindModuleImplementing<ModuleControlSurface>() != null;
        }
    }
}

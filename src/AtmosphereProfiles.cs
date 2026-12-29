using System;
using System.Collections.Generic;
using UnityEngine;

namespace VolumetricPlasma
{
    public enum StarshipFlightPreset
    {
        AutoAllFlights = 0,
        Flight3NightMagenta = 1,
        Flight4FlapBurnThrough = 2,
        Flight6HingeCyanAblation = 3,
        Flight12_13CobaltGold = 4,
        Flight14NightVolumetric = 5,
        Flight15_16Block3Daylight = 6
    }

    public class AtmospherePalette
    {
        public string BodyName;
        public Color ColOnset;          // Upper atmo peach-coral onset
        public Color ColCoreHigh;       // High-alt blinding white-pink core
        public Color ColCorePeak;       // Peak heating blinding white-gold core
        public Color ColSheathMagenta;  // N2+ neon magenta-rose sheath
        public Color ColSheathCobalt;   // N2+ electric royal cobalt/indigo halo
        public Color ColSheathAmber;    // Peak heating golden-amber windward curtain
        public Color ColShearWarm;      // Flap-tip burnt peach-orange oblique cone
        public Color ColAblationSpec;   // Hinge metal/seal turquoise-cyan / chartreuse flash
        public Color ColWakeCool;       // Milky lavender-silver dorsal wake

        public static AtmospherePalette CreateEarthStarshipDefault(string name = "Earth")
        {
            // Directly calibrated from SpaceX Starship Flights 3, 4, 5, 6, 11, 12, 13, 14, 15, 16
            return new AtmospherePalette
            {
                BodyName = name,
                ColOnset         = new Color(1.00f, 0.16f, 0.20f, 1f), // Radiant luminous crimson-red (high-alt onset)
                ColCoreHigh      = new Color(1.00f, 0.88f, 0.96f, 1f), // Blinding luminous white-pink contact rim
                ColCorePeak      = new Color(1.00f, 0.94f, 0.68f, 1f), // Blinding luminous white-gold contact rim
                ColSheathMagenta = new Color(1.00f, 0.26f, 0.80f, 1f), // Radiant electric neon pink-magenta (user green-check!)
                ColSheathCobalt  = new Color(0.48f, 0.22f, 1.00f, 1f), // Ethereal electric violet-purple outer glow
                ColSheathAmber   = new Color(1.00f, 0.68f, 0.18f, 1f), // Radiant blazing golden-yellow
                ColShearWarm     = new Color(1.00f, 0.42f, 0.14f, 1f), // Luminous coral-orange flap stream
                ColAblationSpec  = new Color(0.24f, 0.96f, 1.00f, 1f), // Electric turquoise-cyan hinge flash
                ColWakeCool      = new Color(0.68f, 0.36f, 1.00f, 1f), // Silky translucent violet-lavender wake
            };
        }

        public static AtmospherePalette CreateMarsCO2(string name = "Mars")
        {
            return new AtmospherePalette
            {
                BodyName = name,
                ColOnset         = new Color(0.42f, 0.78f, 0.95f, 1f),
                ColCoreHigh      = new Color(0.88f, 0.98f, 1.00f, 1f),
                ColCorePeak      = new Color(1.00f, 0.93f, 0.78f, 1f),
                ColSheathMagenta = new Color(0.18f, 0.82f, 0.96f, 1f), // CO+/CN cyan
                ColSheathCobalt  = new Color(0.12f, 0.48f, 0.95f, 1f),
                ColSheathAmber   = new Color(0.92f, 0.56f, 0.24f, 1f),
                ColShearWarm     = new Color(0.98f, 0.48f, 0.22f, 1f),
                ColAblationSpec  = new Color(0.50f, 1.00f, 0.65f, 1f),
                ColWakeCool      = new Color(0.65f, 0.86f, 0.95f, 1f),
            };
        }

        public static AtmospherePalette CreateEveVenus(string name = "Eve")
        {
            return new AtmospherePalette
            {
                BodyName = name,
                ColOnset         = new Color(0.75f, 0.42f, 1.00f, 1f),
                ColCoreHigh      = new Color(0.95f, 0.90f, 1.00f, 1f),
                ColCorePeak      = new Color(1.00f, 0.95f, 0.76f, 1f),
                ColSheathMagenta = new Color(0.62f, 0.25f, 1.00f, 1f),
                ColSheathCobalt  = new Color(0.20f, 0.92f, 0.74f, 1f), // dense teal-violet
                ColSheathAmber   = new Color(0.95f, 0.64f, 0.25f, 1f),
                ColShearWarm     = new Color(0.98f, 0.50f, 0.25f, 1f),
                ColAblationSpec  = new Color(0.35f, 1.00f, 0.60f, 1f),
                ColWakeCool      = new Color(0.74f, 0.68f, 0.95f, 1f),
            };
        }

        public static AtmospherePalette CreateGasGiantH2(string name = "Jool")
        {
            return new AtmospherePalette
            {
                BodyName = name,
                ColOnset         = new Color(1.00f, 0.30f, 0.55f, 1f),
                ColCoreHigh      = new Color(0.92f, 0.96f, 1.00f, 1f),
                ColCorePeak      = new Color(1.00f, 0.96f, 0.98f, 1f),
                ColSheathMagenta = new Color(1.00f, 0.16f, 0.48f, 1f), // Hydrogen Balmer-alpha
                ColSheathCobalt  = new Color(0.22f, 0.52f, 1.00f, 1f),
                ColSheathAmber   = new Color(1.00f, 0.44f, 0.65f, 1f),
                ColShearWarm     = new Color(0.98f, 0.68f, 0.35f, 1f),
                ColAblationSpec  = new Color(0.28f, 0.98f, 1.00f, 1f),
                ColWakeCool      = new Color(0.82f, 0.74f, 0.96f, 1f),
            };
        }
    }

    public static class AtmosphereDatabase
    {
        private static readonly Dictionary<string, AtmospherePalette> Palettes =
            new Dictionary<string, AtmospherePalette>(StringComparer.OrdinalIgnoreCase);

        private static bool _loaded;

        public static void LoadFromGameDatabase()
        {
            if (_loaded) return;
            _loaded = true;

            // Built-in defaults covering Stock, KSRSS, and RSS
            Register(AtmospherePalette.CreateEarthStarshipDefault("Kerbin"));
            Register(AtmospherePalette.CreateEarthStarshipDefault("Earth"));
            Register(AtmospherePalette.CreateEarthStarshipDefault("Laythe"));
            Register(AtmospherePalette.CreateMarsCO2("Duna"));
            Register(AtmospherePalette.CreateMarsCO2("Mars"));
            Register(AtmospherePalette.CreateEveVenus("Eve"));
            Register(AtmospherePalette.CreateEveVenus("Venus"));
            Register(AtmospherePalette.CreateEveVenus("Titan"));
            Register(AtmospherePalette.CreateGasGiantH2("Jool"));
            Register(AtmospherePalette.CreateGasGiantH2("Jupiter"));
            Register(AtmospherePalette.CreateGasGiantH2("Saturn"));

            // Allow ModuleManager / custom Atmosphere configs to override or add bodies
            try
            {
                var nodes = GameDatabase.Instance.GetConfigNodes("VOLUMETRIC_PLASMA_ATMO");
                if (nodes != null)
                {
                    foreach (var node in nodes)
                    {
                        string body = node.GetValue("body");
                        if (string.IsNullOrEmpty(body)) continue;
                        var pal = AtmospherePalette.CreateEarthStarshipDefault(body);
                        pal.ColOnset         = ParseColor(node, "colOnset", pal.ColOnset);
                        pal.ColCoreHigh      = ParseColor(node, "colCoreHigh", pal.ColCoreHigh);
                        pal.ColCorePeak      = ParseColor(node, "colCorePeak", pal.ColCorePeak);
                        pal.ColSheathMagenta = ParseColor(node, "colSheathMagenta", pal.ColSheathMagenta);
                        pal.ColSheathCobalt  = ParseColor(node, "colSheathCobalt", pal.ColSheathCobalt);
                        pal.ColSheathAmber   = ParseColor(node, "colSheathAmber", pal.ColSheathAmber);
                        pal.ColShearWarm     = ParseColor(node, "colShearWarm", pal.ColShearWarm);
                        pal.ColAblationSpec  = ParseColor(node, "colAblationSpec", pal.ColAblationSpec);
                        pal.ColWakeCool      = ParseColor(node, "colWakeCool", pal.ColWakeCool);
                        Register(pal);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VolumetricPlasma] Could not read custom atmo configs: {ex.Message}");
            }
        }

        private static void Register(AtmospherePalette pal) => Palettes[pal.BodyName] = pal;

        private static Color ParseColor(ConfigNode node, string key, Color fallback)
        {
            string val = node.GetValue(key);
            if (string.IsNullOrEmpty(val)) return fallback;
            try
            {
                return ConfigNode.ParseColor(val);
            }
            catch
            {
                return fallback;
            }
        }

        public static AtmospherePalette GetForBody(CelestialBody body)
        {
            LoadFromGameDatabase();
            if (body != null && Palettes.TryGetValue(body.name, out var pal))
                return pal;
            return AtmospherePalette.CreateEarthStarshipDefault(body != null ? body.name : "Default");
        }
    }

    public class PlasmaSettings
    {
        public bool Enabled = true;
        public bool SuppressStockFX = true;
        public StarshipFlightPreset Preset = StarshipFlightPreset.AutoAllFlights;

        // Quality & visual tuning
        public int StepCount = 48;             // 32 Low, 48 Med (fast & silky!), 64 High, 96 Ultra
        public float DensityScale = 0.30f;     // User-calibrated default (0.0 .. 2.5)
        public float SmokeIntensity = 0.30f;   // Flight 4 style dorsal/hinge ablation smoke (0.0 .. 2.0)
        public float TrailIntensity = 1.00f;   // Long high-altitude reentry trail behind plasma (Artemis II / Firefly)
        public float AbsorptionScale = 0.85f;
        public float TurbulenceScale = 0.55f;
        public float AblationIntensity = 1.25f;
        public float ShockSharpness = 1.0f;
        public float HullLightIntensity = 1.10f;
        public float SparkIntensity = 0.65f;
        public bool FlipDepthY = false;
        public int DebugMode = 0;

        // Live Reentry Simulator / Preview Mode (scaled to current planet atmosphere, e.g. 68->18km on Kerbin!)
        public bool PreviewMode = false;
        public bool PreviewAutoSweep = false;
        public float PreviewAltKm = 50.0f;     // Auto-clamped to current planet's atmosphere range!
        public float PreviewAoADeg = 60.0f;    // Starship belly-flop ~60 deg AoA
        public bool PreviewBellyFlopDir = true;

        public void GetPresetModifiers(out float cobaltVsMagenta, out float hingeCyanBoost, out float leewardWake, out float sparkMult, out float smokeMult, out Color ablationOverride, out bool overrideAblation)
        {
            cobaltVsMagenta = 0.35f;
            hingeCyanBoost = 0.65f;
            leewardWake = 1.0f;
            sparkMult = 1.0f;
            smokeMult = 1.0f;
            ablationOverride = new Color(0.22f, 0.96f, 1.00f, 1f);
            overrideAblation = false;

            switch (Preset)
            {
                case StarshipFlightPreset.Flight3NightMagenta:
                    cobaltVsMagenta = 0.08f;  // Pure neon rose-magenta streamers
                    hingeCyanBoost = 0.20f;
                    leewardWake = 1.45f;
                    sparkMult = 0.5f;
                    smokeMult = 0.6f;
                    break;
                case StarshipFlightPreset.Flight4FlapBurnThrough:
                    cobaltVsMagenta = 0.25f;
                    hingeCyanBoost = 0.35f;
                    leewardWake = 1.10f;
                    sparkMult = 2.60f;        // Intense molten slag & flying sparks!
                    smokeMult = 2.00f;        // Heavy Flight 4 dorsal/flap ablation smoke!
                    ablationOverride = new Color(1.0f, 0.72f, 0.22f, 1f);
                    overrideAblation = true;
                    break;
                case StarshipFlightPreset.Flight6HingeCyanAblation:
                    cobaltVsMagenta = 0.40f;
                    hingeCyanBoost = 1.45f;   // Vivid turquoise-cyan & lime hinge jets!
                    leewardWake = 1.25f;
                    sparkMult = 1.35f;
                    ablationOverride = new Color(0.20f, 0.98f, 0.92f, 1f);
                    overrideAblation = true;
                    break;
                case StarshipFlightPreset.Flight12_13CobaltGold:
                    cobaltVsMagenta = 0.92f;  // Deep electric royal cobalt-indigo + white-gold!
                    hingeCyanBoost = 0.55f;
                    leewardWake = 1.05f;
                    sparkMult = 0.85f;
                    break;
                case StarshipFlightPreset.Flight14NightVolumetric:
                    cobaltVsMagenta = 0.68f;  // Huge golden-amber windward + cobalt-violet leeward!
                    hingeCyanBoost = 0.40f;
                    leewardWake = 1.35f;
                    sparkMult = 0.75f;
                    break;
                case StarshipFlightPreset.Flight15_16Block3Daylight:
                    cobaltVsMagenta = 0.16f;  // Silky neon magenta-violet + crisp peach flap cone!
                    hingeCyanBoost = 0.35f;
                    leewardWake = 0.95f;
                    sparkMult = 0.65f;
                    break;
            }
        }
    }
}

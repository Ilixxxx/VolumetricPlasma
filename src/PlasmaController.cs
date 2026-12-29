using System;
using System.IO;
using KSP.UI.Screens;
using UnityEngine;

namespace VolumetricPlasma
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class PlasmaController : MonoBehaviour
    {
        public static PlasmaController Instance { get; private set; }

        public PlasmaSettings Settings { get; private set; } = new PlasmaSettings();
        public ReentryState LastState { get; private set; }
        public AtmospherePalette ActivePalette { get; private set; }
        public int CapturedMeshCount => _renderer != null ? _renderer.LastRendererCount : 0;
        public string DiagSummary => _renderer != null ? _renderer.LastDiagSummary : "";
        public void TriggerGpuDiag() => _renderer?.RunGpuDiagnostics(LastState, Settings);

        private PlasmaRenderer _renderer;
        private ReentryTrailRenderer _trailRenderer;
        private PlasmaLightAndSparks _lightAndSparks;
        private StockReentrySuppressor _suppressor;
        private PlasmaUI _ui;
        private ApplicationLauncherButton _toolbarBtn;

        private string SettingsFilePath =>
            Path.Combine(KSPUtil.ApplicationRootPath, "GameData", "VolumetricPlasma", "PluginData", "Settings.cfg");

        private void Awake()
        {
            Instance = this;
            LoadSettings();
            AtmosphereDatabase.LoadFromGameDatabase();

            _ui = new PlasmaUI(this);
            GameEvents.onGUIApplicationLauncherReady.Add(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnAppLauncherDestroyed);

            if (!PlasmaAssets.EnsureLoaded())
            {
                Debug.LogError($"[VolumetricPlasma] Initialization failed: {PlasmaAssets.LastError}");
                if (ApplicationLauncher.Ready)
                    OnAppLauncherReady();
                return;
            }

            _renderer = new PlasmaRenderer();
            _trailRenderer = new ReentryTrailRenderer();
            _lightAndSparks = new PlasmaLightAndSparks();
            _suppressor = new StockReentrySuppressor();

            Camera.onPreCull += OnAnyCameraPreCull;

            if (ApplicationLauncher.Ready)
                OnAppLauncherReady();

            Debug.Log("[VolumetricPlasma] Flight controller ready. Press Alt+P or click toolbar icon to open Starship Reentry controls.");
        }

        private void Update()
        {
            // Alt+P toggles live control & preview panel
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.P))
            {
                _ui?.Toggle();
            }

            // Preview Auto-Sweep simulates a slower 24s full reentry timelapse so all gradual transitions are visible!
            if (Settings.PreviewMode && Settings.PreviewAutoSweep)
            {
                AeroPhysicsModel.GetPreviewAltitudeRangeKm(FlightGlobals.ActiveVessel, out float minKm, out float maxKm);
                Settings.PreviewAltKm -= Time.deltaTime * ((maxKm - minKm) / 24f);
                if (Settings.PreviewAltKm < minKm)
                    Settings.PreviewAltKm = maxKm;
            }
        }

        private void LateUpdate()
        {
            if (_renderer == null) return;

            Vessel vessel = FlightGlobals.ActiveVessel;
            if (vessel == null || MapView.MapIsEnabled)
            {
                LastState = default;
                _renderer.Hide();
                _trailRenderer?.Hide();
                _lightAndSparks.Update(_renderer, LastState, Settings, ActivePalette);
                return;
            }

            ActivePalette = AtmosphereDatabase.GetForBody(vessel.mainBody);
            var pal = ActivePalette ?? AtmospherePalette.CreateEarthStarshipDefault();
            LastState = AeroPhysicsModel.Evaluate(vessel, Settings);

            // Execute GPU silhouette capture + 3D hypersonic flow bake + update native Transparent volume cube
            _renderer.UpdateAndBakeVolume(vessel, LastState, Settings, pal);

            // Update long high-altitude Artemis II / Firefly reentry trail behind the plasma wake
            _trailRenderer?.UpdateTrail(vessel, _renderer, LastState, Settings, pal);

            // Suppress stock KSP reentry cones whenever enabled & hypersonic (or in preview mode)
            _suppressor.UpdateSuppression(Settings.Enabled && Settings.SuppressStockFX && (LastState.Active || vessel.mach > 2.5));

            // Update dual hull lighting & molten sparks
            _lightAndSparks.Update(_renderer, LastState, Settings, ActivePalette);
        }

        private void OnAnyCameraPreCull(Camera cam)
        {
            if (_renderer == null || cam == null || MapView.MapIsEnabled)
                return;

            GetActiveFlightCameras(out Camera nearCam, out Camera farCam);
            bool hasDualPair = nearCam != null && farCam != null &&
                               farCam.farClipPlane > nearCam.farClipPlane * 2f &&
                               farCam.nearClipPlane < nearCam.farClipPlane;
            float splitDist = hasDualPair
                ? Mathf.Lerp(farCam.nearClipPlane, nearCam.farClipPlane, 0.5f)
                : 1e6f;

            if (cam == nearCam)
            {
                _renderer.SyncTransformBeforeCull(cam, FlightGlobals.ActiveVessel);
                _trailRenderer?.ConfigureForCamera(FlightGlobals.ActiveVessel, 0f, hasDualPair ? splitDist : 1e6f);
            }
            else if (hasDualPair && cam == farCam)
            {
                _renderer.EnsureCameraDepthMode(cam);
                _trailRenderer?.ConfigureForCamera(FlightGlobals.ActiveVessel, splitDist, 1e6f);
            }
            else if ((cam.cullingMask & 1) != 0 && cam.farClipPlane < 1e7f)
            {
                // Also guarantee depth texture & full-range FloatingOrigin-synced trail on HullCameraVDS / RealCam / CameraTools
                _renderer.EnsureCameraDepthMode(cam);
                _trailRenderer?.ConfigureForCamera(FlightGlobals.ActiveVessel, 0f, 1e6f);
            }
        }

        private static void GetActiveFlightCameras(out Camera nearCam, out Camera farCam)
        {
            nearCam = null;
            farCam = null;
            if (FlightCamera.fetch != null && FlightCamera.fetch.cameras != null)
            {
                var cams = FlightCamera.fetch.cameras;
                for (int i = 0; i < cams.Length; i++)
                {
                    Camera c = cams[i];
                    if (c == null || !c.enabled || (c.cullingMask & 1) == 0)
                        continue;

                    if (nearCam == null || c.farClipPlane < nearCam.farClipPlane)
                        nearCam = c;
                    if (farCam == null || c.farClipPlane > farCam.farClipPlane)
                        farCam = c;
                }
                if (nearCam == farCam)
                    farCam = null;
            }
            if (nearCam == null)
                nearCam = Camera.main;
        }

        private void OnGUI()
        {
            _ui?.Draw();
        }

        private void OnAppLauncherReady()
        {
            if (_toolbarBtn != null || ApplicationLauncher.Instance == null)
                return;

            _toolbarBtn = ApplicationLauncher.Instance.AddModApplication(
                () => _ui?.SetVisible(true),
                () => _ui?.SetVisible(false),
                null, null, null, null,
                ApplicationLauncher.AppScenes.FLIGHT,
                PlasmaAssets.ToolbarIcon
            );
        }

        private void OnAppLauncherDestroyed()
        {
            if (_toolbarBtn != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(_toolbarBtn);
                _toolbarBtn = null;
            }
        }

        public void SaveSettings()
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsFilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var node = new ConfigNode("VOLUMETRIC_PLASMA_SETTINGS");
                node.AddValue("Enabled", Settings.Enabled);
                node.AddValue("SuppressStockFX", Settings.SuppressStockFX);
                node.AddValue("Preset", (int)Settings.Preset);
                node.AddValue("StepCount", Settings.StepCount);
                node.AddValue("DensityScale", Settings.DensityScale);
                node.AddValue("SmokeIntensity", Settings.SmokeIntensity);
                node.AddValue("TrailIntensity", Settings.TrailIntensity);
                node.AddValue("AbsorptionScale", Settings.AbsorptionScale);
                node.AddValue("TurbulenceScale", Settings.TurbulenceScale);
                node.AddValue("AblationIntensity", Settings.AblationIntensity);
                node.AddValue("ShockSharpness", Settings.ShockSharpness);
                node.AddValue("HullLightIntensity", Settings.HullLightIntensity);
                node.AddValue("SparkIntensity", Settings.SparkIntensity);
                node.AddValue("FlipDepthY", Settings.FlipDepthY);
                node.Save(SettingsFilePath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VolumetricPlasma] Could not save settings: {ex.Message}");
            }
        }

        public void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsFilePath)) return;
                var node = ConfigNode.Load(SettingsFilePath);
                if (node == null) return;

                if (bool.TryParse(node.GetValue("Enabled"), out bool en)) Settings.Enabled = en;
                if (bool.TryParse(node.GetValue("SuppressStockFX"), out bool sup)) Settings.SuppressStockFX = sup;
                if (int.TryParse(node.GetValue("Preset"), out int pre)) Settings.Preset = (StarshipFlightPreset)pre;
                if (int.TryParse(node.GetValue("StepCount"), out int st)) Settings.StepCount = Mathf.Clamp(st, 24, 96);
                if (float.TryParse(node.GetValue("DensityScale"), out float ds)) Settings.DensityScale = Mathf.Clamp(ds, 0f, 2.5f);
                if (float.TryParse(node.GetValue("SmokeIntensity"), out float sm)) Settings.SmokeIntensity = Mathf.Clamp(sm, 0f, 2.0f);
                if (float.TryParse(node.GetValue("TrailIntensity"), out float tr)) Settings.TrailIntensity = Mathf.Clamp(tr, 0f, 2.0f);
                if (float.TryParse(node.GetValue("AbsorptionScale"), out float abs)) Settings.AbsorptionScale = abs;
                if (float.TryParse(node.GetValue("TurbulenceScale"), out float tb)) Settings.TurbulenceScale = tb;
                if (float.TryParse(node.GetValue("AblationIntensity"), out float ab)) Settings.AblationIntensity = ab;
                if (float.TryParse(node.GetValue("ShockSharpness"), out float ss)) Settings.ShockSharpness = ss;
                if (float.TryParse(node.GetValue("HullLightIntensity"), out float hl)) Settings.HullLightIntensity = hl;
                if (float.TryParse(node.GetValue("SparkIntensity"), out float sp)) Settings.SparkIntensity = sp;
                if (bool.TryParse(node.GetValue("FlipDepthY"), out bool fy)) Settings.FlipDepthY = fy;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VolumetricPlasma] Could not load settings: {ex.Message}");
            }
        }

        private void OnDestroy()
        {
            Camera.onPreCull -= OnAnyCameraPreCull;
            GameEvents.onGUIApplicationLauncherReady.Remove(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnAppLauncherDestroyed);
            OnAppLauncherDestroyed();

            _suppressor?.Restore();
            _renderer?.Dispose();
            _trailRenderer?.Dispose();
            _lightAndSparks?.Dispose();
            Instance = null;
        }
    }
}

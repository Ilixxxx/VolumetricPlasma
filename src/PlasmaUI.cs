using UnityEngine;

namespace VolumetricPlasma
{
    public class PlasmaUI
    {
        private readonly PlasmaController _ctrl;
        private bool _visible;
        private Rect _winRect = new Rect(110, 90, 385, 595);
        private const int WindowId = 8492031;

        private static readonly string[] PresetLabels =
        {
            "Starship Auto (Flights 3-16)",
            "Flight 3 (Night Magenta)",
            "Flight 4 (Burn-Through, Smoke & Sparks)",
            "Flight 6 (Cyan Hinge Ablation)",
            "Flights 12-13 (Cobalt & White-Gold)",
            "Flight 14 (Volumetric Night Gold+Violet)",
            "Flights 15-16 (Gold+Blue & Daylight Magenta)"
        };

        private static readonly int[] StepOptions = { 32, 48, 64, 96 };
        private static readonly string[] StepLabels = { "Low (32)", "Med (48)", "High (64)", "Ultra (96)" };
        private static readonly string[] DebugLabels = { "Normal", "3D SDF", "3D Wake", "Cap2D", "Box" };

        public PlasmaUI(PlasmaController ctrl)
        {
            _ctrl = ctrl;
        }

        public void Toggle() => _visible = !_visible;
        public void SetVisible(bool v) => _visible = v;

        public void Draw()
        {
            if (!_visible) return;
            GUI.skin = HighLogic.Skin;
            _winRect = GUILayout.Window(WindowId, _winRect, DrawWindow, "VolumetricPlasma — Starship Reentry (Alt+P)");
        }

        private void DrawWindow(int id)
        {
            var s = _ctrl.Settings;
            var st = _ctrl.LastState;

            GUILayout.BeginVertical();

            // Status telemetry bar
            string statusText;
            if (!PlasmaAssets.IsReady)
                statusText = $"SHADER ERROR: {PlasmaAssets.LastError ?? "not loaded"}";
            else if (st.Active)
                statusText = $"ACTIVE | {st.EquivalentAltKm:F1} km | {st.RegimePhase * 100f:F0}% | Int:{st.MasterIntensity:F2} | Mesh:{_ctrl.CapturedMeshCount}";
            else
                statusText = "Standby (not in hypersonic reentry)";
            if (st.IsStarshipClass) statusText += " [Starship/SEP]";
            GUILayout.Label(statusText);

            s.Enabled = GUILayout.Toggle(s.Enabled, " Enable Plasma");
            s.SuppressStockFX = GUILayout.Toggle(s.SuppressStockFX, " Hide Stock Reentry FX");

            // Flight Presets
            GUILayout.Space(4);
            GUILayout.Label("Starship Profile (Flights 3-6 & 11-16):");
            int pIdx = (int)s.Preset;
            for (int i = 0; i < PresetLabels.Length; i++)
            {
                bool sel = (i == pIdx);
                if (GUILayout.Toggle(sel, " " + PresetLabels[i]))
                    s.Preset = (StarshipFlightPreset)i;
            }

            // Live Reentry Simulator / Preview Mode
            GUILayout.Space(6);
            GUILayout.Label("--- Live Reentry Simulator (Preview) ---");
            s.PreviewMode = GUILayout.Toggle(s.PreviewMode, " Preview Mode (enable here)");
            if (s.PreviewMode)
            {
                AeroPhysicsModel.GetPreviewAltitudeRangeKm(FlightGlobals.ActiveVessel, out float minKm, out float maxKm);
                s.PreviewAltKm = Mathf.Clamp(s.PreviewAltKm, minKm, maxKm);
                s.PreviewAutoSweep = GUILayout.Toggle(s.PreviewAutoSweep, $" Auto Timelapse {maxKm:F0} -> {minKm:F0} km");
                float redKm  = Mathf.Lerp(maxKm, minKm, 0.22f);
                float pinkKm = Mathf.Lerp(maxKm, minKm, 0.50f);
                float f15Km  = Mathf.Lerp(maxKm, minKm, 0.72f);
                float goldKm = Mathf.Lerp(maxKm, minKm, 0.92f);
                GUILayout.Label($"Sim Alt: {s.PreviewAltKm:F1} km ({redKm:F0}=Red, {pinkKm:F0}=Pink, {f15Km:F0}=Yel+Blu, {goldKm:F0}=Gold)");
                s.PreviewAltKm = GUILayout.HorizontalSlider(s.PreviewAltKm, minKm, maxKm);

                GUILayout.Label($"Angle of Attack (Belly-Flop): {s.PreviewAoADeg:F0} deg");
                s.PreviewAoADeg = GUILayout.HorizontalSlider(s.PreviewAoADeg, 0f, 90f);

                s.PreviewBellyFlopDir = GUILayout.Toggle(s.PreviewBellyFlopDir, " Invert Belly / Dorsal Facing");
            }

            // Quality & Fine Tuning
            GUILayout.Space(8);
            GUILayout.Label("Raymarching Quality:");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < StepOptions.Length; i++)
            {
                bool cur = s.StepCount == StepOptions[i];
                if (GUILayout.Button(cur ? $"[{StepLabels[i]}]" : StepLabels[i]))
                    s.StepCount = StepOptions[i];
            }
            GUILayout.EndHorizontal();

            s.DensityScale       = DrawSlider("Plasma Density", s.DensityScale, 0.0f, 2.5f);
            s.SmokeIntensity     = DrawSlider("Ablation Smoke (F4)", s.SmokeIntensity, 0.0f, 2.0f);
            s.TrailIntensity     = DrawSlider("Reentry Trail", s.TrailIntensity, 0.0f, 2.0f);
            s.AbsorptionScale    = DrawSlider("Daylight Absorption", s.AbsorptionScale, 0.1f, 2.0f);
            s.ShockSharpness     = DrawSlider("Bow Shock Sharpness", s.ShockSharpness, 0.5f, 2.0f);
            s.TurbulenceScale    = DrawSlider("Turbulence / Flow", s.TurbulenceScale, 0.1f, 2.0f);
            s.AblationIntensity  = DrawSlider("Flap / Hinge Jets", s.AblationIntensity, 0.0f, 2.5f);
            s.HullLightIntensity = DrawSlider("Hull Lighting", s.HullLightIntensity, 0.0f, 2.5f);
            s.SparkIntensity     = DrawSlider("Ablation Sparks", s.SparkIntensity, 0.0f, 3.0f);

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            s.FlipDepthY = GUILayout.Toggle(s.FlipDepthY, " Flip Depth Y");
            GUILayout.EndHorizontal();

            GUILayout.Label("Debug View:");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < DebugLabels.Length; i++)
            {
                bool cur = s.DebugMode == i;
                if (GUILayout.Button(cur ? $"[{DebugLabels[i]}]" : DebugLabels[i]))
                    s.DebugMode = i;
            }
            if (GUILayout.Button("GPU Diag"))
                _ctrl.TriggerGpuDiag();
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_ctrl.DiagSummary))
                GUILayout.Label("Diag: " + _ctrl.DiagSummary);

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save"))
                _ctrl.SaveSettings();
            if (GUILayout.Button("Reset"))
            {
                bool prev = s.PreviewMode;
                float alt = s.PreviewAltKm;
                var fresh = new PlasmaSettings { PreviewMode = prev, PreviewAltKm = alt };
                s.DensityScale = fresh.DensityScale;
                s.SmokeIntensity = fresh.SmokeIntensity;
                s.TrailIntensity = fresh.TrailIntensity;
                s.AbsorptionScale = fresh.AbsorptionScale;
                s.ShockSharpness = fresh.ShockSharpness;
                s.TurbulenceScale = fresh.TurbulenceScale;
                s.AblationIntensity = fresh.AblationIntensity;
                s.HullLightIntensity = fresh.HullLightIntensity;
                s.SparkIntensity = fresh.SparkIntensity;
                s.StepCount = fresh.StepCount;
                s.DebugMode = 0;
            }
            if (GUILayout.Button("Close"))
                _visible = false;
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private static float DrawSlider(string label, float val, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {val:F2}", GUILayout.Width(175));
            val = GUILayout.HorizontalSlider(val, min, max);
            GUILayout.EndHorizontal();
            return val;
        }
    }
}

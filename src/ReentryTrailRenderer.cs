using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VolumetricPlasma
{
    /// <summary>
    /// VolumetricPlasma v9 — True 3D Volumetric Raymarched Giant Reentry Smoke & Ionization Trail!
    /// Tracks Starship's real curved 3D trajectory over 2.0 - 5.5 kilometers in double-precision
    /// CelestialBody-relative coordinates (100% FloatingOrigin-safe!), fits a smooth 3D cubic Bezier
    /// spline (P0, P1, P2, P3), encloses the entire colossal trail in a tightly fitted 3D bounding box
    /// (up to ~300m wide x 5,500m long!), and renders genuine 3D raymarched billowing clouds with
    /// dual-camera depth slicing (zero clipping / zero double-draw across Camera 00 + Camera 01!),
    /// 3D sun self-shadowing, and blazing internal plasma backlighting!
    /// </summary>
    public class ReentryTrailRenderer : IDisposable
    {
        private const int MaxNodes = 160;

        private struct TrailNode
        {
            public Vector3d RelBodyPosD;
            public float SpawnTime;
        }

        private readonly List<TrailNode> _nodes = new List<TrailNode>(MaxNodes + 4);
        private readonly List<Vector3> _worldPts = new List<Vector3>(MaxNodes + 4);

        private GameObject _trailGO;
        private MeshRenderer _meshRenderer;
        private Material _trailMat;

        private float _animTime;
        private float _lastRecordTime = -999f;
        private CelestialBody _lastBody;
        private Vessel _lastVessel;
        private bool _wasPreview;
        private bool _active;

        private Vector3 _boxOffsetFromVessel;

        public ReentryTrailRenderer()
        {
            _trailGO = new GameObject("VolumetricPlasma_VolumetricReentryTrail");
            _trailGO.layer = 0;
            UnityEngine.Object.DontDestroyOnLoad(_trailGO);

            var mf = _trailGO.AddComponent<MeshFilter>();
            mf.sharedMesh = PlasmaAssets.UnitCubeMesh;

            _meshRenderer = _trailGO.AddComponent<MeshRenderer>();
            _meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _meshRenderer.receiveShadows = false;
            _meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            _meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _meshRenderer.enabled = false;

            if (PlasmaAssets.ReentryTrailShader != null)
            {
                _trailMat = new Material(PlasmaAssets.ReentryTrailShader)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    renderQueue = 3045 // Renders right behind volumetric plasma (3050) for seamless blending!
                };
                _meshRenderer.sharedMaterial = _trailMat;
            }
        }

        public void Hide()
        {
            _active = false;
            if (_meshRenderer != null)
                _meshRenderer.enabled = false;
        }

        public void Clear()
        {
            _nodes.Clear();
            Hide();
        }

        public void UpdateTrail(Vessel vessel, PlasmaRenderer renderer, ReentryState state, PlasmaSettings settings, AtmospherePalette palette)
        {
            if (_trailMat == null || vessel == null || renderer == null || !state.Active ||
                MapView.MapIsEnabled || settings.TrailIntensity <= 0.005f)
            {
                if (!state.Active && _nodes.Count > 0)
                    _nodes.Clear();
                Hide();
                return;
            }

            _animTime += Time.deltaTime * Mathf.Max(state.FlowSpeed, 0.9f);

            CelestialBody body = vessel.mainBody;
            if (vessel != _lastVessel || body != _lastBody || settings.PreviewMode != _wasPreview)
            {
                _nodes.Clear();
                _lastVessel = vessel;
                _lastBody = body;
                _wasPreview = settings.PreviewMode;
            }

            float refR = Mathf.Max(renderer.VesselLateralRadius, 2.0f);
            // Colossal volumetric plume radius:
            // Starts matching Starship's wake (~13-22m radius = ~26-44m wide),
            // swelling rapidly into a GIANT ~110-165m radius (~220-330m WIDE!) billowing 3D smoke column!
            float baseRadiusM = Mathf.Clamp(refR * 3.0f, 9.0f, 28.0f);
            float endRadiusM  = Mathf.Clamp(refR * 25.0f, 75.0f, 165.0f);

            // Start seamlessly inside the rear of Starship's volumetric plasma wake (zero gap!)
            Vector3 anchorWorld = renderer.VesselCenterWorld + renderer.FlowDir * (renderer.VesselAxialHalfDepth + refR * 0.35f);

            Vector3 p0, p1, p2, p3;
            float totalLengthM;

            bool useRealTrajectory = !settings.PreviewMode && body != null && vessel.srf_velocity.magnitude > 160.0;

            if (useRealTrajectory)
            {
                Vector3d anchorRelBody = (Vector3d)anchorWorld - body.position;
                float now = Time.time;

                bool needPush = _nodes.Count == 0;
                if (!needPush)
                {
                    double distMoved = (anchorRelBody - _nodes[0].RelBodyPosD).magnitude;
                    if (distMoved > Mathf.Clamp(refR * 6.0f, 22f, 55f) || (now - _lastRecordTime) > 0.08f)
                        needPush = true;
                }

                if (needPush)
                {
                    _lastRecordTime = now;
                    _nodes.Insert(0, new TrailNode
                    {
                        RelBodyPosD = anchorRelBody,
                        SpawnTime = now
                    });
                    if (_nodes.Count > MaxNodes)
                        _nodes.RemoveAt(_nodes.Count - 1);
                }

                // Linger for 14 seconds -> colossal 2.5 km to 5.5 km real curved high-altitude volumetric smoke trail!
                const float maxAge = 14.0f;
                for (int i = _nodes.Count - 1; i >= 1; i--)
                {
                    if (now - _nodes[i].SpawnTime > maxAge)
                        _nodes.RemoveAt(i);
                }

                _worldPts.Clear();
                _worldPts.Add(anchorWorld);
                for (int i = 0; i < _nodes.Count; i++)
                {
                    Vector3 wp = (Vector3)(body.position + _nodes[i].RelBodyPosD);
                    if (i == 0 && Vector3.SqrMagnitude(wp - anchorWorld) < 2.0f) continue;
                    _worldPts.Add(wp);
                }

                if (_worldPts.Count < 2)
                {
                    p0 = anchorWorld;
                    p3 = anchorWorld + renderer.FlowDir * 180f;
                    p1 = Vector3.Lerp(p0, p3, 0.333f);
                    p2 = Vector3.Lerp(p0, p3, 0.666f);
                    totalLengthM = 180f;
                }
                else
                {
                    FitCubicBezier(_worldPts, out p0, out p1, out p2, out p3, out totalLengthM);
                    if (totalLengthM > 5600f)
                    {
                        float s = 5600f / totalLengthM;
                        p1 = p0 + (p1 - p0) * s;
                        p2 = p0 + (p2 - p0) * s;
                        p3 = p0 + (p3 - p0) * s;
                        totalLengthM = 5600f;
                    }
                }
            }
            else
            {
                // Preview Mode: colossal 2,400m - 3,400m gracefully curved 3D volumetric billowing smoke arc!
                totalLengthM = Mathf.Clamp(refR * 520f, 1800f, 3400f);
                Vector3 flow = renderer.FlowDir.normalized;
                Vector3 upArc = renderer.FlowUp.normalized;

                p0 = anchorWorld;
                p1 = anchorWorld + flow * (totalLengthM * 0.33f) + upArc * (totalLengthM * 0.015f);
                p2 = anchorWorld + flow * (totalLengthM * 0.67f) + upArc * (totalLengthM * 0.055f);
                p3 = anchorWorld + flow * totalLengthM           + upArc * (totalLengthM * 0.125f);
            }

            // Build tight oriented 3D bounding box enclosing the ENTIRE curved volumetric trail + full billows!
            Vector3 chord = p3 - p0;
            float chordLen = Mathf.Max(chord.magnitude, 25f);
            Vector3 fwd = chord / chordLen;
            Vector3 refUp = Mathf.Abs(Vector3.Dot(fwd, renderer.FlowUp)) < 0.92f ? renderer.FlowUp : Vector3.up;
            Vector3 right = Vector3.Cross(refUp, fwd).normalized;
            Vector3 up = Vector3.Cross(fwd, right).normalized;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            Vector3[] ctrl = { p0, p1, p2, p3 };
            float[] rads = { baseRadiusM, Mathf.Lerp(baseRadiusM, endRadiusM, 0.52f), Mathf.Lerp(baseRadiusM, endRadiusM, 0.84f), endRadiusM };

            for (int i = 0; i < 4; i++)
            {
                float pad = rads[i] * 1.48f;
                float px = Vector3.Dot(ctrl[i], right);
                float py = Vector3.Dot(ctrl[i], up);
                float pz = Vector3.Dot(ctrl[i], fwd);
                if (px - pad < minX) minX = px - pad;
                if (px + pad > maxX) maxX = px + pad;
                if (py - pad < minY) minY = py - pad;
                if (py + pad > maxY) maxY = py + pad;
                if (pz - pad < minZ) minZ = pz - pad;
                if (pz + pad > maxZ) maxZ = pz + pad;
            }

            Vector3 boxCenterW = right * (0.5f * (minX + maxX)) + up * (0.5f * (minY + maxY)) + fwd * (0.5f * (minZ + maxZ));
            Vector3 boxScale = new Vector3(
                Mathf.Max(maxX - minX, 30f),
                Mathf.Max(maxY - minY, 30f),
                Mathf.Max(maxZ - minZ, 60f));
            Quaternion boxRot = Quaternion.LookRotation(fwd, up);

            _boxOffsetFromVessel = boxCenterW - vessel.transform.position;
            _trailGO.transform.position = boxCenterW;
            _trailGO.transform.rotation = boxRot;
            _trailGO.transform.localScale = boxScale;

            // Sun / atmospheric lighting direction for realistic 3D cloud self-shadowing
            Vector3 sunDir = Vector3.up;
            if (Sun.Instance != null && Sun.Instance.sun != null)
                sunDir = (Sun.Instance.sun.position - vessel.transform.position).normalized;
            else if (body != null)
                sunDir = (vessel.transform.position - body.position).normalized;

            ComputeTrailColors(state.RegimePhase, palette, out Color colHead, out Color colMid, out Color colTail);

            float trailSteps = Mathf.Clamp(settings.StepCount * 0.85f, 34f, 58f);
            // Smooth visual response so the trail stays rich during early entry AND peak heating
            float trailMaster = Mathf.Pow(Mathf.Clamp01(state.MasterIntensity), 0.72f);

            // Pass spline control points relative to boxCenterW so they stay 100% FloatingOrigin-locked!
            Vector3 p0Rel = p0 - boxCenterW;
            Vector3 p1Rel = p1 - boxCenterW;
            Vector3 p2Rel = p2 - boxCenterW;
            Vector3 p3Rel = p3 - boxCenterW;

            _trailMat.SetTexture("_NoiseVol3D", PlasmaAssets.NoiseVol3D);
            _trailMat.SetVector("_TrailParams",   new Vector4(settings.TrailIntensity, _animTime, settings.SmokeIntensity, settings.FlipDepthY ? 1f : 0f));
            _trailMat.SetVector("_TrailDims",     new Vector4(baseRadiusM, endRadiusM, totalLengthM, trailSteps));
            _trailMat.SetVector("_TrailSunDir",   new Vector4(sunDir.x, sunDir.y, sunDir.z, trailMaster));
            _trailMat.SetVector("_TrailCamSlice", new Vector4(0f, 1e6f, 0f, 0f));
            _trailMat.SetVector("_TrailP0",       new Vector4(p0Rel.x, p0Rel.y, p0Rel.z, 1f));
            _trailMat.SetVector("_TrailP1",       new Vector4(p1Rel.x, p1Rel.y, p1Rel.z, 1f));
            _trailMat.SetVector("_TrailP2",       new Vector4(p2Rel.x, p2Rel.y, p2Rel.z, 1f));
            _trailMat.SetVector("_TrailP3",       new Vector4(p3Rel.x, p3Rel.y, p3Rel.z, 1f));
            _trailMat.SetVector("_TrailColHead",  colHead);
            _trailMat.SetVector("_TrailColMid",   colMid);
            _trailMat.SetVector("_TrailColTail",  colTail);

            _active = true;
            _meshRenderer.enabled = true;
        }

        private static void FitCubicBezier(List<Vector3> pts, out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3, out float totalLen)
        {
            int n = pts.Count;
            p0 = pts[0];
            p3 = pts[n - 1];

            totalLen = 0f;
            for (int i = 1; i < n; i++)
                totalLen += Vector3.Distance(pts[i - 1], pts[i]);
            totalLen = Mathf.Max(totalLen, 10f);

            Vector3 q1 = SamplePolylineAtFrac(pts, totalLen * 0.3333f);
            Vector3 q2 = SamplePolylineAtFrac(pts, totalLen * 0.6667f);

            p1 = (-5f * p0 + 18f * q1 - 9f * q2 + 2f * p3) / 6f;
            p2 = ( 2f * p0 -  9f * q1 + 18f * q2 - 5f * p3) / 6f;
        }

        private static Vector3 SamplePolylineAtFrac(List<Vector3> pts, float targetDist)
        {
            float accum = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                float seg = Vector3.Distance(pts[i - 1], pts[i]);
                if (accum + seg >= targetDist && seg > 1e-4f)
                {
                    float f = (targetDist - accum) / seg;
                    return Vector3.Lerp(pts[i - 1], pts[i], f);
                }
                accum += seg;
            }
            return pts[pts.Count - 1];
        }

        private static void ComputeTrailColors(float phase, AtmospherePalette pal, out Color head, out Color mid, out Color tail)
        {
            float tRedToPink     = Mathf.SmoothStep(0.26f, 0.54f, phase);
            float tPinkToYelBlue = Mathf.SmoothStep(0.50f, 0.76f, phase);
            float tYelBlueToGold = Mathf.SmoothStep(0.76f, 0.98f, phase);

            // Stage 1: Red -> warm smoky rose-amber -> moody lavender-grey vapor
            Color h1 = pal.ColOnset;
            Color m1 = new Color(0.95f, 0.38f, 0.40f, 1f);
            Color t1 = new Color(0.66f, 0.60f, 0.72f, 1f);

            // Stage 2: Pink/Magenta -> Firefly luminous pink-lavender -> billowing silver-lavender clouds
            Color h2 = pal.ColSheathMagenta;
            Color m2 = new Color(0.96f, 0.62f, 0.92f, 1f);
            Color t2 = new Color(0.80f, 0.76f, 0.88f, 1f);

            // Stage 3: Flight 15 Yellow-Blue -> misty golden-blue -> pale sunlit silver-blue smoke
            Color h3 = new Color(0.98f, 0.78f, 0.34f, 1f);
            Color m3 = new Color(0.74f, 0.78f, 0.92f, 1f);
            Color t3 = new Color(0.80f, 0.84f, 0.92f, 1f);

            // Stage 4: Artemis II / Firefly peak Gold-White -> glowing peach-lavender -> dramatic sunlit purplish-grey smoke!
            Color h4 = new Color(1.00f, 0.86f, 0.44f, 1f);
            Color m4 = new Color(0.96f, 0.74f, 0.68f, 1f);
            Color t4 = new Color(0.78f, 0.74f, 0.82f, 1f);

            head = Color.Lerp(Color.Lerp(Color.Lerp(h1, h2, tRedToPink), h3, tPinkToYelBlue), h4, tYelBlueToGold);
            mid  = Color.Lerp(Color.Lerp(Color.Lerp(m1, m2, tRedToPink), m3, tPinkToYelBlue), m4, tYelBlueToGold);
            tail = Color.Lerp(Color.Lerp(Color.Lerp(t1, t2, tRedToPink), t3, tPinkToYelBlue), t4, tYelBlueToGold);
        }

        /// <summary>
        /// Locks box position right after FloatingOrigin shifts AND assigns exact per-camera
        /// depth slice [sliceMinM..sliceMaxM] so KSP's Camera 00 (near) and Camera 01 (far)
        /// composite the colossal 5km volumetric trail with ZERO seams and ZERO double-drawing!
        /// </summary>
        public void ConfigureForCamera(Vessel vessel, float sliceMinM, float sliceMaxM)
        {
            if (!_active || _trailGO == null || _meshRenderer == null || !_meshRenderer.enabled || vessel == null)
                return;

            _trailGO.transform.position = vessel.transform.position + _boxOffsetFromVessel;
            if (_trailMat != null)
                _trailMat.SetVector("_TrailCamSlice", new Vector4(sliceMinM, sliceMaxM, 0f, 0f));
        }

        public void Dispose()
        {
            if (_trailMat != null) UnityEngine.Object.Destroy(_trailMat);
            if (_trailGO != null) UnityEngine.Object.Destroy(_trailGO);
        }
    }
}

#include "UnityBuiltin.hlsl"

// VolumetricPlasma v9 — True 3D Volumetric Raymarched Giant Reentry Smoke & Ionization Trail
// Renders a massive (2.0km - 5.5km long, up to ~250-330m wide!) genuinely 3D volumetric billowing
// reentry smoke & plasma trail following Starship's real curved 3D trajectory via a cubic Bezier spline.
// Features:
//   - True 3D volumetric raymarching with adaptive step spacing & dual-camera depth partitioning
//     (Camera 00 renders [0..splitDist] with pixel-perfect Starship occlusion; Camera 01 renders
//      [splitDist..5.5km] seamlessly behind it — ZERO clipping, ZERO double-draw, ZERO seams!)
//   - Far-plane vertex depth clamping so 5km bounding boxes NEVER get clipped by Camera 00 (far=750m).
//   - Sculpted 3D curl-warped billowing smoke clouds with real 3D sun self-shadowing (Beer-Powder),
//     ambient sky bounce, and blazing internal plasma core backlighting (Artemis II + Firefly look!).

Texture3D<float4> _NoiseVol3D         : register(t0);
Texture2D<float>  _CameraDepthTexture : register(t1);

SamplerState sampler_NoiseVol3D         : register(s0);
SamplerState sampler_CameraDepthTexture : register(s1);

float4 _TrailParams;   // x = trailIntensity [0..2], y = animTime, z = smokeBoost, w = flipDepthY
float4 _TrailDims;     // x = baseRadiusM, y = endRadiusM, z = totalLengthM, w = stepCount (32..56)
float4 _TrailSunDir;   // xyz = directional sunlight / sky light direction in world space, w = masterIntensity
float4 _TrailCamSlice; // x = nearSliceM (0 on Cam00, splitDist on Cam01), y = farSliceM (splitDist on Cam00, 1e6 on Cam01), z = unused, w = unused
float4 _TrailP0;       // xyz = spline start (behind Starship plasma) relative to boxCenterW
float4 _TrailP1;       // xyz = spline control point 1 relative to boxCenterW
float4 _TrailP2;       // xyz = spline control point 2 relative to boxCenterW
float4 _TrailP3;       // xyz = spline far tail relative to boxCenterW
float4 _TrailColHead;  // Hot luminous plasma-matched color at head
float4 _TrailColMid;   // Luminous misty pink-lavender / warm golden ionization core
float4 _TrailColTail;  // Billowing turbulent purplish-grey / silvery-white lingering Artemis II smoke

struct VSIn
{
    float4 pos : POSITION;
};

struct PSIn
{
    float4 clipPos   : SV_POSITION;
    float3 worldPos  : TEXCOORD0;
    float4 screenPos : TEXCOORD1;
};

PSIn VSMain(VSIn i)
{
    PSIn o;
    float4 wp = mul(unity_ObjectToWorld, float4(i.pos.xyz, 1.0));
    float4 cp = mul(unity_MatrixVP, wp);

    float4 sp = cp * 0.5;
    sp.xy = float2(sp.x, sp.y * _ProjectionParams.x) + sp.w;
    sp.zw = cp.zw;

    // Far-plane depth clamping (ZTest Always + ZWrite Off):
    // Prevents huge 3-5km back-faces from being clipped by KSP Camera 00 (far=750m),
    // while leaving cp.x, cp.y, cp.w (and behind-camera near clipping) 100% untouched!
    if (cp.w > 0.0)
    {
        if (_ZBufferParams.x > 0.0)
            cp.z = max(cp.z, 1e-5 * cp.w);     // DX11 Reversed-Z (far = 0)
        else
            cp.z = min(cp.z, 0.99999 * cp.w);  // Standard-Z (far = w)
    }

    o.clipPos   = cp;
    o.worldPos  = wp.xyz;
    o.screenPos = sp;
    return o;
}

float InterleavedGradientNoise(float2 pix)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    return frac(magic.z * frac(dot(pix, magic.xy)));
}

bool IntersectUnitBox(float3 ro, float3 rd, out float tNear, out float tFar)
{
    float3 invD = 1.0 / (abs(rd) < 1e-6 ? float3(1e-6, 1e-6, 1e-6) : rd);
    float3 t0 = (-0.5 - ro) * invD;
    float3 t1 = ( 0.5 - ro) * invD;
    float3 tmin = min(t0, t1);
    float3 tmax = max(t0, t1);
    tNear = max(max(tmin.x, tmin.y), tmin.z);
    tFar  = min(min(tmax.x, tmax.y), tmax.z);
    return (tFar > max(tNear, 0.0));
}

float3 EvalCubic(float u)
{
    float om = 1.0 - u;
    float om2 = om * om;
    float u2 = u * u;
    return _TrailP0.xyz * (om2 * om)
         + _TrailP1.xyz * (3.0 * om2 * u)
         + _TrailP2.xyz * (3.0 * om * u2)
         + _TrailP3.xyz * (u2 * u);
}

float3 EvalCubicDeriv(float u)
{
    float om = 1.0 - u;
    return 3.0 * om * om * (_TrailP1.xyz - _TrailP0.xyz)
         + 6.0 * om * u  * (_TrailP2.xyz - _TrailP1.xyz)
         + 3.0 * u  * u  * (_TrailP3.xyz - _TrailP2.xyz);
}

float4 PSMain(PSIn i) : SV_Target
{
    float trailInt = _TrailParams.x * _TrailSunDir.w;
    if (trailInt <= 0.002)
        discard;

    float2 screenUV = i.screenPos.xy / max(i.screenPos.w, 1e-5);
    if (_TrailParams.w > 0.5)
        screenUV.y = 1.0 - screenUV.y;

    // World-space ray (parameter t is in TRUE WORLD METERS!)
    float3 rayOriginW = _WorldSpaceCameraPos.xyz;
    float3 rayDirW    = normalize(i.worldPos - rayOriginW);
    float3 rayOriginV = mul(unity_WorldToObject, float4(rayOriginW, 1.0)).xyz;
    float3 rayDirV    = mul((float3x3)unity_WorldToObject, rayDirW);

    float tNear, tFar;
    if (!IntersectUnitBox(rayOriginV, rayDirV, tNear, tFar))
        discard;

    // Exact hardware depth occlusion against Starship hull, flaps, clouds & terrain
    float rawDepth = _CameraDepthTexture.SampleLevel(sampler_CameraDepthTexture, screenUV, 0);
    float eyeDepth = LinearEyeDepth(rawDepth);
    float cosFwd   = max(-mul((float3x3)unity_MatrixV, rayDirW).z, 0.05);
    float sceneRayDistW = eyeDepth / cosFwd;

    // Dual-camera depth slice partition (Camera 00: [0..splitDist], Camera 01: [splitDist..1e6])
    float sliceMin = max(_TrailCamSlice.x, 0.0);
    float sliceMax = (_TrailCamSlice.y > 1.0) ? _TrailCamSlice.y : 1e6;

    float tStart = max(tNear, sliceMin);
    float tEnd   = min(min(tFar, sceneRayDistW), sliceMax);
    if (tEnd <= tStart + 0.05)
        discard;

    int steps = clamp((int)_TrailDims.w, 30, 58);
    float raySpan = tEnd - tStart;
    float invSteps = 1.0 / (float)steps;

    // Adaptive quadratic bias: finer steps close to camera/head, larger steps deep into the 4km tail
    float quadBias = saturate((raySpan - 220.0) / 900.0) * 0.52;
    float jitter = frac(InterleavedGradientNoise(i.clipPos.xy) + frac(_TrailParams.y * 1.6180339887));

    float baseRadM   = max(_TrailDims.x, 6.0);
    float endRadM    = max(_TrailDims.y, 65.0);
    float totalLenM  = max(_TrailDims.z, 120.0);
    float animT      = _TrailParams.y;
    float smokeBoost = _TrailParams.z;
    float3 sunDir    = normalize(_TrailSunDir.xyz);

    // Box-centered coordinates (100% immune to KSP FloatingOrigin shifts!)
    float3 boxOriginW  = mul(unity_ObjectToWorld, float4(0.0, 0.0, 0.0, 1.0)).xyz;
    float3 boxUpW      = normalize(mul((float3x3)unity_ObjectToWorld, float3(0.0, 1.0, 0.0)));
    float3 rayStartRel = rayOriginW - boxOriginW;

    // Chord vector for fast initial projection u0 along the curved orbital trajectory
    float3 chord      = _TrailP3.xyz - _TrailP0.xyz;
    float  chordLenSq = max(dot(chord, chord), 1.0);

    // Subtle forward/back Henyey-Greenstein sun scattering phase for sunlit smoke billows
    float cosSunView = dot(rayDirW, sunDir);
    float hgPhase    = lerp(0.88, 1.28, pow(saturate(cosSunView * 0.5 + 0.5), 2.5));

    float3 accumLight    = float3(0.0, 0.0, 0.0);
    float  transmittance = 1.0;

    [loop]
    for (int s = 0; s < steps; s++)
    {
        if (transmittance < 0.015)
            break;

        float f0 = ((float)s + jitter) * invSteps;
        float t  = tStart + raySpan * lerp(f0, f0 * f0, quadBias);
        float dt = (raySpan * invSteps) * lerp(1.0, 2.0 * f0, quadBias);

        float3 pW = rayStartRel + rayDirW * t;

        // Fast 1-step Newton projection onto the curved 3D trajectory spline C(u)
        float u = saturate(dot(pW - _TrailP0.xyz, chord) / chordLenSq);
        float3 cPos = EvalCubic(u);
        float3 cTan = EvalCubicDeriv(u);
        float  tanLenSq = max(dot(cTan, cTan), 1.0);
        u = saturate(u + dot(pW - cPos, cTan) / tanLenSq);
        cPos = EvalCubic(u);

        float3 rel   = pW - cPos;
        float  distM = length(rel);

        // Colossal expanding 3D volumetric smoke radius (baseRadM ~14m -> endRadM ~115-160m = ~230-320m wide!)
        float radM  = lerp(baseRadM, endRadM, pow(u, 0.56));
        float rNorm = distM / max(radM, 1.0);

        // Fast spatial skip outside the billowing 3D plume envelope
        if (rNorm < 1.42)
        {
            // Seamless longitudinal envelope: smooth handoff out of Starship's plasma wake -> colossal lingering trail!
            float headFade = smoothstep(0.0, 0.042, u);
            float tailFade = smoothstep(1.0, 0.74, u);
            float camFade  = smoothstep(1.5, 9.0, t);
            float env = headFade * tailFade * camFade;

            if (env > 0.002)
            {
                // Stable twist-free cylindrical 3D frame anchored to the bounding box's Up axis
                float3 tanDir = normalize(cTan + float3(1e-5, 0.0, 0.0));
                float3 side1  = normalize(cross(boxUpW, tanDir));
                float3 side2  = cross(tanDir, side1);

                // Expanding 3D cloud eddy scale: tight vortices near Starship -> huge billowing clouds at 3 km!
                float cellM    = lerp(baseRadM * 1.45, endRadM * 0.72, pow(u, 0.58));
                float scaleInv = 1.0 / max(cellM, 8.0);

                float xCyl = dot(rel, side1) * scaleInv;
                float yCyl = dot(rel, side2) * scaleInv;
                float zCyl = (u * totalLenM) * (scaleInv * 0.42) - animT * 0.65;
                float3 localCyl = float3(xCyl, yCyl, zCyl);

                // Octave 1: Colossal billowing 3D cloud masses + 3D curl warp
                float4 n1 = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, localCyl * 0.62, 0);
                float3 curlOff = (n1.gba - 0.5) * (0.32 + 0.60 * u);

                // Octave 2: Crisp swirling turbulent cauliflower smoke puffs & vortex tendrils
                float4 n2 = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, localCyl * 1.55 + curlOff, 0);

                // Sculpt the outer 3D silhouette with puffy protruding smoke billows (NOT a smooth cylinder!)
                float fbm        = n1.r * 0.58 + n2.g * 0.42;
                float fineDetail = n2.r;
                float turbGrow   = smoothstep(0.008, 0.18, u);
                float edgePerturb = (fbm - 0.42) * (0.42 + 0.58 * turbGrow);

                // Subtle twin wake vortex lobe modulation near the head for natural Starship flap wake continuity
                float wakeVortex = 1.0 + 0.16 * (1.0 - smoothstep(0.0, 0.35, u)) * cos(atan2(yCyl, xCyl + 1e-5) * 2.0 + u * 8.0);

                float radialMask = smoothstep(1.18, 0.06, rNorm - edgePerturb);
                float billowDens = lerp(
                    0.88 + 0.28 * fbm,
                    smoothstep(0.14, 0.82, fbm * 0.72 + fineDetail * 0.38) * 1.48,
                    turbGrow
                );

                float localDens = radialMask * billowDens * wakeVortex * env * trailInt * (0.92 + 0.45 * smokeBoost);

                if (localDens > 0.002)
                {
                    // True 3D Volumetric Cloud Self-Shadowing (1 light-direction sample -> sculpted sunlit puffs!)
                    float3 sunCylStep = float3(
                        dot(sunDir, side1),
                        dot(sunDir, side2),
                        dot(sunDir, tanDir) * 0.42
                    ) * 0.36;
                    float nSun = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, (localCyl + sunCylStep) * 0.62, 0).r;

                    float3 outNorm = (distM > 0.01) ? (rel / distM) : sunDir;
                    float ndl = saturate(dot(outNorm, sunDir) * 0.5 + 0.5);

                    // Cloud shadow: bright sunlit crests where nSun < fbm (less smoke toward sun), deep shaded bellies!
                    float shadowOcc = saturate((nSun - fbm) * 1.85 + 0.48);
                    float beerSun   = exp(-shadowOcc * 1.35 * lerp(0.55, 1.15, turbGrow));
                    float powder    = 1.0 - 0.35 * exp(-localDens * 1.8); // soft silver-lining on puff edges
                    float sunShade  = lerp(0.32, 1.32, saturate(ndl * 0.55 + beerSun * 0.65) * powder) * hgPhase;

                    // Blazing internal plasma backlighting near head & ionization mid-core (Artemis II + Firefly!)
                    float headGlow = exp(-u * 5.8) * saturate(1.05 - rNorm * 0.82);
                    float midIon   = exp(-pow((u - 0.16) / 0.28, 2.0)) * saturate(1.0 - rNorm * 0.72);

                    float tHeadToMid = smoothstep(0.02, 0.26, u);
                    float tMidToTail = smoothstep(0.20, 0.60, u);

                    // Color transition: blazing plasma-lit fire core -> luminous pink/gold mist -> 3D sunlit billowing smoke!
                    float3 smokeBodyCol = lerp(
                        lerp(_TrailColHead.rgb, _TrailColMid.rgb, tHeadToMid),
                        _TrailColTail.rgb * sunShade,
                        tMidToTail
                    );
                    float3 coreScatter = _TrailColHead.rgb * (headGlow * 1.85) + _TrailColMid.rgb * (midIon * 0.78);

                    // Thick Beer-Lambert volumetric extinction normalized to plume radius -> genuinely dense billowing 3D clouds!
                    float sigmaT = localDens * (1.75 / max(radM, 10.0)) * lerp(1.15, 1.85, tMidToTail);
                    float3 stepEmit = (smokeBodyCol * 1.02 + coreScatter) * sigmaT * lerp(1.48, 1.04, tMidToTail);

                    float stepExt   = sigmaT * dt;
                    float stepTrans = exp(-stepExt);
                    float3 integEmit = (stepExt > 1e-4)
                        ? (stepEmit * ((1.0 - stepTrans) / max(sigmaT, 1e-4)))
                        : (stepEmit * dt);

                    accumLight    += transmittance * integEmit;
                    transmittance *= stepTrans;
                }
            }
        }
    }

    float alpha = saturate(1.0 - transmittance);
    if (alpha <= 0.002 && (accumLight.r + accumLight.g + accumLight.b) <= 0.002)
        discard;

    return float4(accumLight, alpha);
}

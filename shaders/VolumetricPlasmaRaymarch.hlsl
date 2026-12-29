#include "UnityBuiltin.hlsl"

// VolumetricPlasma v8 — 3D SDF + 75m Physics Wake + Extended Red / Smooth 4-Stage Spectrum + Reworked Flight-4 Smoke
// Key v8 upgrades:
//   1) Longer initial Crimson-Red phase + slow, gradual onset + ultra-wide silky transitions across all 4 stages
//   2) Balanced, softly blended Flight-15 Yellow-Gold / Atmospheric Blue stage (no longer dominated by neon blue)
//   3) Reworked 3-zone Flight-4 ablation smoke matching real Starship onboard footage:
//      (A) silky-streaky white-silver dorsal spine vapor,
//      (B) billowing turbulent warm-backlit flap-hinge burn-through smoke & vortex curls,
//      (C) subtle elongated smoky striations weaving through the outer plasma curtain!

Texture3D<float4> _ShipSdf3D          : register(t0);
Texture3D<float4> _WakeVol3D          : register(t1);
Texture3D<float4> _NoiseVol3D         : register(t2);
Texture2D<float>  _CameraDepthTexture : register(t3);
Texture2D<float4> _DebugTex2D         : register(t4);

SamplerState sampler_ShipSdf3D          : register(s0);
SamplerState sampler_WakeVol3D          : register(s1);
SamplerState sampler_NoiseVol3D         : register(s2);
SamplerState sampler_CameraDepthTexture : register(s3);
SamplerState sampler_DebugTex2D         : register(s4);

float4   _RegimeParams;      // x = regimePhase [0..1], y = masterIntensity, z = animTime, w = stepCount (32..96)
float4   _StyleParams;       // x = densityScale [0..2.5], y = absorptionScale, z = turbulenceScale, w = ablationIntensity
float4   _FlightModParams;   // x = cobaltVsMagenta [0..1], y = hingeCyanBoost, z = leewardWakeStrength, w = debugMode (0..4)
float4   _WakeBoxSizeM;      // xyz = full wake box size (m), w = refRadius (m)
float4   _FlowDirShipLocal;  // xyz = FlowDir in vessel-local space (unit), w = standoffM (m)
float4   _DepthFlags;        // x = flipDepthY (0/1), y = densityNorm [0..1], z = shockSharpness, w = smokeIntensity [0..2]
float4x4 _WakeLocalToShipUvw;// Maps wake-box local pos [-0.5..+0.5]^3 directly to cached vessel-local _ShipSdf3D UVW!

// Radiant luminous spectral palette
float4 _ColOnset;         // Luminous crimson-red onset
float4 _ColCoreHigh;      // Blinding white-pink contact rim
float4 _ColCorePeak;      // Blinding white-gold contact rim
float4 _ColSheathMagenta; // Radiant electric neon pink-magenta
float4 _ColSheathCobalt;  // Ethereal electric violet-purple outer glow
float4 _ColSheathAmber;   // Radiant blazing golden-yellow
float4 _ColShearWarm;     // Luminous peach-orange outer wake
float4 _ColAblationSpec;  // Electric turquoise-cyan hinge flash
float4 _ColWakeCool;      // Silky translucent violet-lavender wake

struct VSIn
{
    float4 pos : POSITION;
};

struct PSIn
{
    float4 clipPos : SV_POSITION;
    float3 worldPos : TEXCOORD0;
    float4 screenPos : TEXCOORD1;
};

PSIn VSMain(VSIn i)
{
    PSIn o;
    float4 wp = mul(unity_ObjectToWorld, float4(i.pos.xyz, 1.0));
    float4 cp = mul(unity_MatrixVP, wp);
    o.clipPos = cp;
    o.worldPos = wp.xyz;

    float4 sp = cp * 0.5;
    sp.xy = float2(sp.x, sp.y * _ProjectionParams.x) + sp.w;
    sp.zw = cp.zw;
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

float4 PSMain(PSIn i) : SV_Target
{
    float2 screenUV = i.screenPos.xy / max(i.screenPos.w, 1e-5);
    if (_DepthFlags.x > 0.5)
        screenUV.y = 1.0 - screenUV.y;

    float dbgMode = _FlightModParams.w;
    if (dbgMode > 3.5)
        return float4(0.95, 0.15, 0.95, 0.72);

    float masterInt  = _RegimeParams.y;
    float densScale  = max(_StyleParams.x, 0.0);
    float smokeScale = max(_DepthFlags.w, 0.0);
    if (dbgMode < 0.5 && (masterInt <= 0.001 || (densScale <= 0.0005 && smokeScale <= 0.0005)))
        discard;

    float3 rayOriginW = _WorldSpaceCameraPos.xyz;
    float3 rayDirW    = normalize(i.worldPos - rayOriginW);
    float3 rayOriginV = mul(unity_WorldToObject, float4(rayOriginW, 1.0)).xyz;
    float3 rayDirV    = mul((float3x3)unity_WorldToObject, rayDirW);

    float tNear, tFar;
    if (!IntersectUnitBox(rayOriginV, rayDirV, tNear, tFar))
        discard;

    // Debug views: 1=3D SDF, 2=3D Wake, 3=Cap2D
    if (dbgMode > 0.5 && dbgMode < 3.5)
    {
        float3 midV = rayOriginV + rayDirV * (0.5 * (max(tNear, 0.0) + tFar));
        if (dbgMode < 1.5)
        {
            float3 us = mul(_WakeLocalToShipUvw, float4(midV, 1.0)).xyz;
            float4 sd = _ShipSdf3D.SampleLevel(sampler_ShipSdf3D, saturate(us), 0);
            float wf = dot(sd.gba, -_FlowDirShipLocal.xyz) * 0.5 + 0.5;
            return float4(saturate(sd.r / 6.0), wf, 1.0 - saturate(sd.r * 2.0), 0.88);
        }
        else if (dbgMode < 2.5)
        {
            float4 wk = _WakeVol3D.SampleLevel(sampler_WakeVol3D, saturate(midV + 0.5), 0);
            return float4(wk.r, wk.g, wk.b, 0.88);
        }
        else
        {
            float4 c = _DebugTex2D.SampleLevel(sampler_DebugTex2D, saturate(midV.xy + 0.5), 0);
            return float4(c.rgb, 0.88);
        }
    }

    // Hardware depth occlusion against hull, tiles, flaps, clouds & terrain
    float rawDepth = _CameraDepthTexture.SampleLevel(sampler_CameraDepthTexture, screenUV, 0);
    float eyeDepth = LinearEyeDepth(rawDepth);
    float cosFwd = max(-mul((float3x3)unity_MatrixV, rayDirW).z, 0.05);
    float sceneRayDistW = eyeDepth / cosFwd;

    float tStart = max(tNear, 0.0);
    float tEnd   = min(tFar, sceneRayDistW);
    if (tEnd <= tStart + 1e-4)
        discard;

    int steps = clamp((int)_RegimeParams.w, 24, 96);
    float raySpan = tEnd - tStart;
    float dt = raySpan / (float)steps;

    float jitter = frac(InterleavedGradientNoise(i.clipPos.xy) + frac(_RegimeParams.z * 1.6180339887));
    float t = tStart + dt * jitter;

    float3 wakeSizeM   = _WakeBoxSizeM.xyz;
    float  refR        = max(_WakeBoxSizeM.w, 1.5);
    float  standoffM   = _FlowDirShipLocal.w;
    float3 flowDirLoc  = _FlowDirShipLocal.xyz;
    float  densityNorm = saturate(_DepthFlags.y);
    float  shockSharp  = max(_DepthFlags.z, 0.4);

    float rawCoreThick = lerp(0.55, 0.26, densityNorm) * clamp(refR / 4.5, 0.45, 2.2) / shockSharp;
    float coreThickM   = max(rawCoreThick, dt * 0.58);

    float phase      = saturate(_RegimeParams.x);
    float animT      = _RegimeParams.z;
    float absScale   = _StyleParams.y;
    float turbScale  = _StyleParams.z;
    float ablatScale = _StyleParams.w;

    // -----------------------------------------------------------------------
    // Ultra-Smooth 4-Stage Spectral Timeline (Extended Red + Very Slow Progressive Crossfades!):
    //   Stage 1 (0.00..0.34): Extended Crimson-Red onset (gradual fade-in, stays red longer!)
    //   Trans 1->2 (0.26..0.54): Slow 28% silky crossfade Red -> Electric Pink/Violet
    //   Stage 2 (0.44..0.60): Radiant Electric Neon Pink-Magenta & Translucent Violet
    //   Trans 2->3 (0.50..0.76): Slow 26% silky crossfade Pink/Violet -> Blended Yellow-Gold & Soft Blue
    //   Stage 3 (0.64..0.84): Flight 15 Soft Blended Yellow-Gold + Atmospheric Cyan-Blue (50/50 balanced!)
    //   Trans 3->4 (0.76..0.98): Slow 22% silky crossfade Yellow/Blue -> Warm Golden-Amber & Copper-Orange
    // -----------------------------------------------------------------------
    float tRedToPink     = smoothstep(0.26, 0.54, phase);
    float tPinkToYelBlue = smoothstep(0.50, 0.76, phase);
    float tYelBlueToGold = smoothstep(0.76, 0.98, phase);

    float wViolet     = tRedToPink * (1.0 - tPinkToYelBlue);
    float wYellowBlue = tPinkToYelBlue * (1.0 - tYelBlueToGold);
    float wLateGold   = tYelBlueToGold;

    // Stage 1: Extended Luminous Crimson-Red
    float3 s1Core   = float3(1.00, 0.68, 0.60);
    float3 s1Main   = _ColOnset.rgb;
    float3 s1Outer  = float3(0.90, 0.10, 0.20);
    float3 s1Flap   = float3(1.00, 0.30, 0.14);
    float3 s1Wake   = float3(0.84, 0.08, 0.20);

    // Stage 2: Radiant Electric Neon Pink-Magenta & Translucent Violet
    float3 s2Core   = _ColCoreHigh.rgb;
    float3 s2Main   = lerp(_ColSheathMagenta.rgb, _ColSheathCobalt.rgb, _FlightModParams.x * 0.30);
    float3 s2Outer  = lerp(_ColSheathCobalt.rgb, _ColWakeCool.rgb, 0.42);
    float3 s2Flap   = lerp(_ColSheathMagenta.rgb, _ColCoreHigh.rgb, 0.38);
    float3 s2Wake   = _ColWakeCool.rgb;

    // Stage 3: Flight 15 Softly Blended Half-Yellow-Gold / Half-Atmospheric-Blue (toned down & well mixed!)
    float3 f15Yellow   = float3(0.96, 0.72, 0.22); // Warm golden-yellow (slightly softer)
    float3 f15Blue     = float3(0.26, 0.54, 0.86); // Soft realistic atmospheric cyan-blue (NOT neon!)
    float3 f15MixWake  = float3(0.38, 0.50, 0.74); // Gently blended warm-blue outer wake!
    float3 s3Core      = float3(1.00, 0.94, 0.76);
    float3 s3Main      = f15Yellow;                // Inner & mid plasma = warm yellow-gold
    float3 s3Outer     = lerp(f15Blue, f15Yellow, 0.22); // Softly mixed blue-gold transition!
    float3 s3Flap      = float3(0.98, 0.76, 0.28); // Golden-amber flap stream
    float3 s3Wake      = f15MixWake;               // Balanced cool blue-amber wake

    // Stage 4: Warm Golden-Amber & Copper-Orange
    float3 s4Core   = _ColCorePeak.rgb;
    float3 s4Main   = _ColSheathAmber.rgb;
    float3 s4Outer  = _ColShearWarm.rgb;
    float3 s4Flap   = lerp(_ColSheathAmber.rgb, _ColCorePeak.rgb, 0.35);
    float3 s4Wake   = _ColShearWarm.rgb;

    float3 coreColor     = lerp(lerp(lerp(s1Core,  s2Core,  tRedToPink), s3Core,  tPinkToYelBlue), s4Core,  tYelBlueToGold);
    float3 mainSheathCol = lerp(lerp(lerp(s1Main,  s2Main,  tRedToPink), s3Main,  tPinkToYelBlue), s4Main,  tYelBlueToGold);
    float3 outerAuraCol  = lerp(lerp(lerp(s1Outer, s2Outer, tRedToPink), s3Outer, tPinkToYelBlue), s4Outer, tYelBlueToGold);
    float3 flapStreamCol = lerp(lerp(lerp(s1Flap,  s2Flap,  tRedToPink), s3Flap,  tPinkToYelBlue), s4Flap,  tYelBlueToGold);
    float3 wakeCol       = lerp(lerp(lerp(s1Wake,  s2Wake,  tRedToPink), s3Wake,  tPinkToYelBlue), s4Wake,  tYelBlueToGold);

    // Gentle intensity moderation specifically during the Yellow-Blue phase so it feels refined & balanced
    float stageIntensityMod = lerp(1.0, 0.84, wYellowBlue);

    // Smoke palette calibrated from real Starship Flight 4 & 5/6 onboard cameras:
    //  - Dorsal spine vapor: cool milky white-silver
    //  - Flap hinge burn-through plume: dense warm-lit grey-white / smoky char backlit by adjacent plasma!
    float3 smokeSpineCol  = lerp(float3(0.82, 0.87, 0.96), outerAuraCol, 0.14);
    float3 smokeHingeLit  = lerp(float3(0.76, 0.72, 0.70), mainSheathCol, 0.32);
    float3 smokeHingeDark = lerp(float3(0.34, 0.28, 0.28), outerAuraCol * 0.45, 0.22);

    // Precompute affine step for uvwShip (ZERO 4x4 multiplies inside loop!)
    float3 uvwShipOrigin = mul(_WakeLocalToShipUvw, float4(rayOriginV, 1.0)).xyz;
    float3 uvwShipDir    = mul((float3x3)_WakeLocalToShipUvw, rayDirV);

    float dtEff    = dt / refR;
    float effDens  = masterInt * densScale * stageIntensityMod;
    float effSmoke = masterInt * smokeScale;
    float invL     = 1.0 / max(refR * 2.2, 5.0);

    float3 accumLight = float3(0.0, 0.0, 0.0);
    float transmittance = 1.0;
    float smokeAlphaAccum = 0.0;

    [loop]
    for (int s = 0; s < steps; s++)
    {
        if (transmittance < 0.03)
            break;

        float3 posV    = rayOriginV + rayDirV * t;
        float3 uvwWake = posV + 0.5;

        float2 edgeXY = min(uvwWake.xy, 1.0 - uvwWake.xy);
        float baseMask = smoothstep(0.0, 0.10, min(edgeXY.x, edgeXY.y)) *
                         smoothstep(0.0, 0.04, uvwWake.z) *
                         smoothstep(0.0, 0.16, 1.0 - uvwWake.z) *
                         smoothstep(0.20, 0.90, t);

        if (baseMask > 0.002)
        {
            float4 wk = _WakeVol3D.SampleLevel(sampler_WakeVol3D, uvwWake, 0);
            float wakeSheath = wk.r;
            float flapStream = wk.g;
            float plasmaTemp = wk.b;
            float shockBoost = wk.a;

            float3 uvwShip = uvwShipOrigin + uvwShipDir * t;
            bool inShipBox = all(uvwShip >= 0.01) && all(uvwShip <= 0.99);

            float dShockCore     = 0.0;
            float dHullSheath    = 0.0;
            float outsideSolid   = 1.0;
            float spineVaporSrc  = 0.0;
            float hingeVortexSrc = 0.0;

            if (inShipBox)
            {
                float4 sd = _ShipSdf3D.SampleLevel(sampler_ShipSdf3D, uvwShip, 0);
                float  d3D = sd.r;
                float3 nLoc = sd.gba;
                float  nLen = length(nLoc);

                outsideSolid = smoothstep(0.06, 0.28, d3D) * smoothstep(0.10, 0.45, nLen);

                if (outsideSolid > 0.005)
                {
                    float windFacing = dot(nLoc / max(nLen, 1e-4), -flowDirLoc);

                    float localStandoff = standoffM * lerp(0.50, 1.06, saturate(windFacing));
                    float dFromShock    = d3D - localStandoff;

                    float windCoreMask   = smoothstep(-0.18, 0.34, windFacing);
                    float windSheathMask = smoothstep(-0.32, 0.20, windFacing);

                    float outerSlope = exp(-pow(max(dFromShock, 0.0) / max(coreThickM * 1.15, 0.24), 2.0));
                    float innerSlope = exp(-pow(max(-dFromShock, 0.0) / max(localStandoff * 0.85, 0.30), 2.0));
                    float shockBell  = (dFromShock >= 0.0) ? outerSlope : innerSlope;
                    dShockCore = shockBell * windCoreMask * (0.55 + 0.50 * saturate(windFacing)) * outsideSolid;

                    float auraDecay = exp(-pow(max(dFromShock, 0.0) / max(refR * 0.62, 1.8), 1.45)) *
                                      smoothstep(-localStandoff * 0.95, coreThickM * 0.35, dFromShock);
                    dHullSheath = auraDecay * windSheathMask * outsideSolid;

                    // Reworked Flight-4 / Flight-5 smoke sources directly from true 3D hull geometry:
                    if (effSmoke > 0.001)
                    {
                        // Zone A: Tight streaky white-silver vapor hugging the dorsal stainless-steel spine!
                        float dorsalMask = smoothstep(-0.10, -0.58, windFacing);
                        spineVaporSrc = dorsalMask * exp(-pow(max(d3D - 0.18, 0.0) / max(refR * 0.26, 0.85), 1.6)) * outsideSolid;

                        // Zone B: Swirling turbulent vortex smoke curling right behind the flap hinges & leeward shoulder!
                        float shoulderMask = smoothstep(0.30, -0.15, windFacing) * smoothstep(-0.85, -0.20, windFacing);
                        hingeVortexSrc = shoulderMask * exp(-pow(max(d3D - 0.55, 0.0) / max(refR * 0.52, 1.65), 1.5)) * outsideSolid;
                    }

                    // Keep immediate leeward pocket clear of bright plasma for crystal-clear flap cam
                    float leePocket = smoothstep(-0.25, -0.62, windFacing) * exp(-d3D / max(refR * 0.55, 1.8));
                    wakeSheath *= (1.0 - leePocket * 0.82);
                    flapStream *= (1.0 - leePocket * 0.78);
                }
                else
                {
                    wakeSheath = 0.0;
                    flapStream = 0.0;
                }
            }

            float sig = (dShockCore + dHullSheath + wakeSheath + flapStream) * step(0.0005, effDens) +
                        (spineVaporSrc + hingeVortexSrc + wakeSheath + flapStream) * step(0.0005, effSmoke);

            if (sig > 0.002)
            {
                float3 posM = uvwWake * wakeSizeM;
                float wakeAge = saturate(1.0 - plasmaTemp * 0.92);

                // Ultra-subtle laminar silk sheen in wake (100% glass-smooth on bow shock)
                float silkFlow = 1.0;
                if (effDens > 0.0005 && wakeAge > 0.08 && turbScale > 0.05)
                {
                    float3 flowUV = float3(posM.xy * invL * 1.45, posM.z * invL * 0.06 - animT * 1.55);
                    float nL = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, flowUV, 0).r;
                    silkFlow = lerp(1.0, 0.82 + 0.36 * smoothstep(0.15, 0.85, nL), wakeAge * 0.55 * turbScale);
                }

                float3 stepEmit = float3(0.0, 0.0, 0.0);
                float  sigmaT   = 0.0;

                // --- A. Optically-Thin Luminous Plasma Contribution ---
                if (effDens > 0.0005)
                {
                    float finalCore   = (dShockCore * 1.05 + shockBoost * 0.28 * outsideSolid) * baseMask;
                    float finalFlap   = flapStream * silkFlow * ablatScale * outsideSolid * baseMask;
                    float finalSheath = max(dHullSheath * 0.72, wakeSheath * 0.98) * silkFlow * (0.78 + 0.28 * _FlightModParams.z) * outsideSolid * baseMask;

                    // Wide, smooth temperature blend -> during Stage 3, Yellow-Gold fills inner/mid ~55% and blends silkily into soft Blue!
                    float T = saturate(plasmaTemp + finalCore * 0.70);
                    float splitLo = lerp(0.10, 0.06, wYellowBlue);
                    float splitHi = lerp(0.72, 0.52, wYellowBlue);
                    float3 localSheathCol = lerp(outerAuraCol, mainSheathCol, smoothstep(splitLo, splitHi, T));
                    localSheathCol = lerp(wakeCol, localSheathCol, smoothstep(0.02, lerp(0.38, 0.44, wYellowBlue), T + dHullSheath * 0.75));

                    float hingeCyan = smoothstep(0.60, 0.96, flapStream) * (wViolet * 0.16 + (wYellowBlue + wLateGold) * 0.55) * _FlightModParams.y;
                    float3 localFlapCol = lerp(outerAuraCol, flapStreamCol, smoothstep(0.10, 0.55, T));
                    localFlapCol = lerp(localFlapCol, _ColAblationSpec.rgb * 1.20, saturate(hingeCyan));

                    stepEmit += (
                        coreColor      * (finalCore   * 3.10) +
                        localFlapCol   * (finalFlap   * 1.75) +
                        localSheathCol * (finalSheath * 1.22)
                    ) * effDens;

                    sigmaT += (
                        finalCore   * 0.18 +
                        finalFlap   * 0.10 +
                        finalSheath * 0.045
                    ) * effDens * absScale;
                }

                // --- B. Reworked 3-Zone Starship Flight-4 / Flight-5 Ablation Smoke ---
                if (effSmoke > 0.0005)
                {
                    // Zone A: High-speed streaky white-silver dorsal spine vapor (14:1 stretched)
                    // Zone B: Turbulent billowing flap-hinge burn-through smoke & curling vortex plume
                    // Zone C: Fine smoky longitudinal striations weaving through outer plasma curtain
                    float smokeCamFade = smoothstep(0.45, 1.45, t);
                    float hingeJetMask = max(hingeVortexSrc, flapStream * 1.15 * outsideSolid);
                    float outerStriationMask = wakeSheath * (0.45 + 0.55 * wakeAge) * outsideSolid;

                    if ((spineVaporSrc + hingeJetMask + outerStriationMask) > 0.015)
                    {
                        // 1) Streaky flow noise (for Zone A dorsal spine & Zone C fine smoky streaks!)
                        float3 strUV = float3(posM.xy * invL * 4.4, posM.z * invL * 0.24 - animT * 2.65);
                        float4 nStr  = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, strUV, 0);
                        float  fineStreak = smoothstep(0.28, 0.86, nStr.g);

                        // 2) Billowing turbulent vortex smoke (for Zone B flap-hinge burn-through & wake billows!)
                        float3 billUV1 = float3(posM.xy * invL * 2.4, posM.z * invL * 0.55 - animT * 2.20);
                        float4 nB1     = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, billUV1, 0);
                        float2 curlW   = (nB1.ba - 0.5) * 0.26;
                        float3 billUV2 = float3(posM.xy * invL * 5.2 + curlW, posM.z * invL * 1.05 - animT * 3.35);
                        float  nB2     = _NoiseVol3D.SampleLevel(sampler_NoiseVol3D, billUV2, 0).r;
                        float  billow  = smoothstep(0.22, 0.85, nB1.r * 0.55 + nB2 * 0.45);
                        // Brighter on billow ridges (plasma-backlit!) & darker smoky core in troughs for genuine 3D volume!
                        float  lightFrac = saturate(0.28 + 0.72 * nB2 + plasmaTemp * 0.40);

                        float dSpine  = spineVaporSrc * (0.35 + 1.10 * fineStreak) * baseMask * smokeCamFade;
                        float dHinge  = hingeJetMask  * (0.20 + 1.25 * billow)     * baseMask * smokeCamFade;
                        float dOuterS = outerStriationMask * (0.12 + 0.42 * fineStreak * billow) * baseMask * smokeCamFade;

                        float sigSpine = dSpine  * 0.48 * effSmoke;
                        float sigHinge = dHinge  * 0.72 * effSmoke;
                        float sigOuter = dOuterS * 0.26 * effSmoke;

                        // Authentic smoky scattering vs absorption:
                        //  - Dorsal spine vapor glows softly silky white-silver
                        //  - Flap-hinge smoke has real smoky contrast (lit warm edges + shadowed char core!)
                        //  - Outer smoky striations subtly tint & texture the outer wake curtain
                        float3 hingeCol = lerp(smokeHingeDark, smokeHingeLit, lightFrac);
                        float3 outerCol = lerp(smokeHingeDark * 0.9, smokeHingeLit, 0.45);

                        stepEmit += smokeSpineCol * (sigSpine * 0.82)
                                  + hingeCol      * (sigHinge * 0.76)
                                  + outerCol      * (sigOuter * 0.55);

                        float totSmokeSig = sigSpine + sigHinge + sigOuter;
                        sigmaT += totSmokeSig;
                        smokeAlphaAccum += totSmokeSig * dtEff;
                    }
                }

                if (sigmaT > 1e-5 || (stepEmit.r + stepEmit.g + stepEmit.b) > 1e-5)
                {
                    float stepExt   = sigmaT * dtEff;
                    float stepTrans = exp(-stepExt);
                    float3 integEmit = (stepExt > 1e-4)
                        ? (stepEmit * ((1.0 - stepTrans) / max(sigmaT, 1e-4)))
                        : (stepEmit * dtEff);

                    accumLight    += transmittance * integEmit;
                    transmittance *= stepTrans;
                }
            }
        }

        t += dt;
    }

    // Filmic luminous chromatic shoulder
    float lum = max(accumLight.r, max(accumLight.g, accumLight.b));
    if (lum > 1e-4)
    {
        float targetLum = (lum / (1.0 + 0.42 * lum)) * 1.95;
        float3 radiantCol = accumLight * (targetLum / lum);
        float hotRim = smoothstep(1.35, 3.60, lum) * 0.58;
        accumLight = lerp(radiantCol, float3(targetLum, targetLum * 0.94, targetLum * 0.96), hotRim);
    }

    // Optically-thin plasma + authentic translucent-billowing smoke opacity
    float plasmaAlpha = saturate(1.0 - transmittance) * 0.48;
    float smokeAlpha  = saturate(1.0 - exp(-smokeAlphaAccum * 0.95)) * 0.82;
    float alpha       = max(plasmaAlpha, smokeAlpha);
    return float4(accumLight, alpha);
}

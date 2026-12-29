#include "UnityBuiltin.hlsl"

// Generalized 6-Face Orthogonal Visual-Hull Capture for True 3D SDF Reconstruction.
// Projects live vessel geometry (including moving Starship flaps) along ANY orthonormal
// basis (_CapAxisU, _CapAxisV, _CapAxisW) with explicit D3D11 clip-space coordinates —
// 100% immune to double GL.GetGPUProjectionMatrix Y/Z inversions!

float4 _CapOrigin;        // xyz = ShipBoxCenterWorld, w = zMode (+1 minW RevZ, +2 minW StdZ, -1 maxW RevZ, -2 maxW StdZ)
float4 _CapAxisU;         // xyz = unit U axis, w = halfExtentU (meters)
float4 _CapAxisV;         // xyz = unit V axis, w = halfExtentV (meters)
float4 _CapAxisW;         // xyz = unit W axis, w = fullSpanW (meters)
float4 _PartThermalInfo;  // x = normalized skin temp [0..1], y = isFlap [0..1], z = ablationBoost, w = unused

struct VSIn
{
    float4 pos : POSITION;
};

struct PSIn
{
    float4 clipPos : SV_POSITION;
    float depthW01 : TEXCOORD0;
};

PSIn VSMain(VSIn i)
{
    PSIn o;
    float4 worldPos = mul(unity_ObjectToWorld, float4(i.pos.xyz, 1.0));
    float3 rel = worldPos.xyz - _CapOrigin.xyz;

    float lu = dot(rel, _CapAxisU.xyz) / max(_CapAxisU.w, 0.001);
    float lv = dot(rel, _CapAxisV.xyz) / max(_CapAxisV.w, 0.001);
    float lw = saturate(dot(rel, _CapAxisW.xyz) / max(_CapAxisW.w, 0.001) + 0.5);

    // Exact hardware depth ordering:
    // minW (+1 RevZ -> 1-lw, +2 StdZ -> lw): smallest lw wins!
    // maxW (-1 RevZ -> lw,   -2 StdZ -> 1-lw): largest lw wins!
    float clipZ;
    if (_CapOrigin.w > 0.0)
        clipZ = (_CapOrigin.w > 1.5) ? lw : (1.0 - lw);
    else
        clipZ = (_CapOrigin.w < -1.5) ? (1.0 - lw) : lw;

    // D3D11 NDC: clip.x = lu -> u = 0.5*lu+0.5; clip.y = -lv -> v = 0.5*lv+0.5 (1:1 with Compute & Sample!)
    o.clipPos = float4(lu, -lv, clipZ, 1.0);
    o.depthW01 = lw;
    return o;
}

float4 PSMainCapture(PSIn i) : SV_Target
{
    // R = normalized depth [0..1] along W, G = isFlap [0..1], B = part thermal/ablation, A = occupancy (1)
    return float4(i.depthW01, _PartThermalInfo.y, saturate(_PartThermalInfo.x * 0.6 + _PartThermalInfo.z), 1.0);
}

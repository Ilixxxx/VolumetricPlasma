#ifndef UNITY_BUILTIN_HLSL
#define UNITY_BUILTIN_HLSL

// Exact Unity 2019.4.18f1 built-in constant buffer layouts (verified against KSP 1.12.5 shaders)

cbuffer UnityPerCamera
{
    float4 _Time;                 // offset 0
    float4 _SinTime;              // offset 16
    float4 _CosTime;              // offset 32
    float4 unity_DeltaTime;       // offset 48
    float3 _WorldSpaceCameraPos;  // offset 64
    float _PadCam0;               // offset 76
    float4 _ProjectionParams;     // offset 80  (x=flip, y=near, z=far, w=1/far)
    float4 _ScreenParams;         // offset 96  (x=w, y=h, z=1+1/w, w=1+1/h)
    float4 _ZBufferParams;        // offset 112 (x=1-f/n, y=f/n, z=x/f, w=y/f)
    float4 unity_OrthoParams;     // offset 128 (x=width, y=height, z=unused, w=1 if ortho)
}; // size = 144 bytes

cbuffer UnityPerDraw
{
    float4x4 unity_ObjectToWorld; // offset 0
    float4x4 unity_WorldToObject; // offset 64
    float4 unity_LODFade;         // offset 128
    float4 unity_WorldTransformParams; // offset 144
    float4 _PadDraw0;             // offset 160
}; // size = 176 bytes

cbuffer UnityPerFrame
{
    float4 glstate_lightmodel_ambient;   // 0
    float4 unity_AmbientSky;             // 16
    float4 unity_AmbientEquator;         // 32
    float4 unity_AmbientGround;          // 48
    float4 unity_IndirectSpecColor;      // 64
    float4 _PadFrame0[4];                // 80..143
    float4x4 unity_MatrixV;              // 144
    float4x4 unity_MatrixInvV;           // 208
    float4x4 unity_MatrixVP;             // 272
    float4 _PadFrame1[2];                // 336..367
}; // size = 368 bytes

inline float LinearEyeDepth(float z)
{
    return 1.0 / (_ZBufferParams.z * z + _ZBufferParams.w);
}

inline float Linear01Depth(float z)
{
    return 1.0 / (_ZBufferParams.x * z + _ZBufferParams.y);
}

#endif

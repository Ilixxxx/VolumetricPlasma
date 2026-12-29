#!/usr/bin/env python3
"""
Builds the complete VolumetricPlasma v6 Unity 2019.4.18f1 AssetBundle (VolumetricPlasma.bundle)
from pure HLSL + ComputeShader sources using fxc.exe — ZERO Unity Editor required!
"""

import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TOOLS = os.path.join(ROOT, "tools")
SHADERS_DIR = os.path.join(ROOT, "shaders")
OUT_BUNDLE = os.path.join(ROOT, "GameData", "VolumetricPlasma", "Shaders", "VolumetricPlasma.bundle")

sys.path.insert(0, TOOLS)
import unity_shader_compiler as usc


def read_text(path):
    with open(path, "r", encoding="utf-8") as f:
        return f.read()


def compile_pair(src, entry, target):
    full = usc.compile_hlsl(src, entry, target, include_dirs=[SHADERS_DIR], strip=False)
    stripped = usc.compile_hlsl(src, entry, target, include_dirs=[SHADERS_DIR], strip=True)
    return full, stripped


def main():
    print("=== Compiling VolumetricPlasma v9 Shaders (3D SDF + 75m Wake + Flight-4 Smoke + Giant 3D Volumetric Trail) ===")

    # 1. WindwardCapture.hlsl (Generalized 6-face orthogonal depth & flap capture)
    print("  [1/5] WindwardCapture.hlsl ...")
    wc_src = read_text(os.path.join(SHADERS_DIR, "WindwardCapture.hlsl"))
    wc_vs, wc_vs_s = compile_pair(wc_src, "VSMain", "vs_4_0")
    wc_ps, wc_ps_s = compile_pair(wc_src, "PSMainCapture", "ps_4_0")

    wc_shader = usc.build_shader_object(
        "VolumetricPlasma/WindwardCapture",
        [
            {
                "vs_dxbc": wc_vs, "vs_stripped": wc_vs_s,
                "ps_dxbc": wc_ps, "ps_stripped": wc_ps_s,
                "state": usc.make_render_state(cull=0, zwrite=1, ztest=4, src_blend=1, dst_blend=0, pass_name="AxisCapture"),
            },
        ],
        properties=[],
    )

    # 2. VolumetricPlasmaRaymarch.hlsl (High-FPS Liquid-Silk 3D SDF + Advected Wake + Flight-4 Smoke)
    print("  [2/5] VolumetricPlasmaRaymarch.hlsl ...")
    rm_src = read_text(os.path.join(SHADERS_DIR, "VolumetricPlasmaRaymarch.hlsl"))
    rm_vs, rm_vs_s = compile_pair(rm_src, "VSMain", "vs_4_0")
    rm_ps, rm_ps_s = compile_pair(rm_src, "PSMain", "ps_4_0")

    trans_tags = {"IGNOREPROJECTOR": "true", "QUEUE": "Transparent", "RenderType": "Transparent"}
    rm_shader = usc.build_shader_object(
        "VolumetricPlasma/Raymarch",
        [
            {
                "vs_dxbc": rm_vs, "vs_stripped": rm_vs_s,
                "ps_dxbc": rm_ps, "ps_stripped": rm_ps_s,
                "state": usc.make_render_state(
                    cull=1,         # Cull Front -> works inside volume & on flap cameras!
                    zwrite=0,       # ZWrite Off
                    ztest=8,        # ZTest Always -> clipped manually via _CameraDepthTexture
                    src_blend=1,    # Blend One
                    dst_blend=10,   # OneMinusSrcAlpha (Optically-thin emissive plasma)
                    src_blend_a=1,
                    dst_blend_a=10,
                    pass_name="",
                    tags=trans_tags,
                ),
            }
        ],
        properties=[
            ("_ShipSdf3D", "Ship 3D SDF", 4, (0, 0, 0, 0), 3),
            ("_WakeVol3D", "Wake 3D Vol", 4, (0, 0, 0, 0), 3),
            ("_NoiseVol3D", "Noise Volume 3D", 4, (0, 0, 0, 0), 3),
            ("_DebugTex2D", "Debug Tex 2D", 4, (0, 0, 0, 0), 2),
            ("_RegimeParams", "Regime Params", 1, (0.4, 1, 0, 48), 0),
            ("_StyleParams", "Style Params", 1, (0.30, 0.85, 0.55, 1.25), 0),
            ("_FlightModParams", "Flight Mod Params", 1, (0.30, 0.60, 1, 0), 0),
            ("_WakeBoxSizeM", "Wake Box Size M", 1, (36, 56, 76, 4.5), 0),
            ("_FlowDirShipLocal", "FlowDir Local", 1, (0, -0.5, 0.86, 0.7), 0),
            ("_DepthFlags", "Depth Flags", 1, (0, 0.5, 1.0, 0), 0),
            ("_ColOnset", "Col Onset", 0, (1.00, 0.16, 0.20, 1), 0),
            ("_ColCoreHigh", "Col Core High", 0, (1.00, 0.88, 0.96, 1), 0),
            ("_ColCorePeak", "Col Core Peak", 0, (1.00, 0.94, 0.68, 1), 0),
            ("_ColSheathMagenta", "Col Magenta", 0, (1.00, 0.26, 0.80, 1), 0),
            ("_ColSheathCobalt", "Col Cobalt", 0, (0.48, 0.22, 1.00, 1), 0),
            ("_ColSheathAmber", "Col Amber", 0, (1.00, 0.68, 0.18, 1), 0),
            ("_ColShearWarm", "Col Shear", 0, (1.00, 0.42, 0.14, 1), 0),
            ("_ColAblationSpec", "Col Ablation", 0, (0.24, 0.96, 1.00, 1), 0),
            ("_ColWakeCool", "Col Wake", 0, (0.68, 0.36, 1.00, 1), 0),
        ],
        subshader_tags=trans_tags,
    )

    # 3. ReentryTrail.hlsl (True 3D Volumetric Raymarched Giant 1.5-3.5km Reentry Smoke Trail!)
    print("  [3/5] ReentryTrail.hlsl ...")
    rt_src = read_text(os.path.join(SHADERS_DIR, "ReentryTrail.hlsl"))
    rt_vs, rt_vs_s = compile_pair(rt_src, "VSMain", "vs_4_0")
    rt_ps, rt_ps_s = compile_pair(rt_src, "PSMain", "ps_4_0")

    rt_shader = usc.build_shader_object(
        "VolumetricPlasma/ReentryTrail",
        [
            {
                "vs_dxbc": rt_vs, "vs_stripped": rt_vs_s,
                "ps_dxbc": rt_ps, "ps_stripped": rt_ps_s,
                "state": usc.make_render_state(
                    cull=1,         # Cull Front -> works even when camera flies INSIDE the giant 3D smoke trail!
                    zwrite=0,       # ZWrite Off
                    ztest=8,        # ZTest Always -> clipped pixel-perfectly via _CameraDepthTexture!
                    src_blend=1,    # Blend One
                    dst_blend=10,   # OneMinusSrcAlpha (True Beer-Lambert volumetric smoke)
                    src_blend_a=1,
                    dst_blend_a=10,
                    pass_name="",
                    tags=trans_tags,
                ),
            }
        ],
        properties=[
            ("_NoiseVol3D", "Noise Volume 3D", 4, (0, 0, 0, 0), 3),
            ("_TrailParams", "Trail Params", 1, (1.0, 0, 0.30, 0), 0),
            ("_TrailDims", "Trail Dims", 1, (14.0, 120.0, 2600.0, 44.0), 0),
            ("_TrailSunDir", "Trail Sun Dir", 1, (0.0, 1.0, 0.0, 1.0), 0),
            ("_TrailCamSlice", "Trail Cam Slice", 1, (0.0, 1e6, 0.0, 0.0), 0),
            ("_TrailP0", "Trail P0", 1, (0, 0, -500, 1), 0),
            ("_TrailP1", "Trail P1", 1, (0, 0, -166, 1), 0),
            ("_TrailP2", "Trail P2", 1, (0, 0, 166, 1), 0),
            ("_TrailP3", "Trail P3", 1, (0, 0, 500, 1), 0),
            ("_TrailColHead", "Col Head", 0, (1.00, 0.72, 0.34, 1), 0),
            ("_TrailColMid", "Col Mid", 0, (0.90, 0.60, 0.76, 1), 0),
            ("_TrailColTail", "Col Tail", 0, (0.68, 0.64, 0.74, 1), 0),
        ],
        subshader_tags=trans_tags,
    )

    # 4. NoiseGen.compute
    print("  [4/5] NoiseGen.compute ...")
    ng_src = read_text(os.path.join(SHADERS_DIR, "NoiseGen.compute"))
    ng_cs = usc.compile_hlsl(ng_src, "GenerateNoise3D", "cs_5_0", include_dirs=[SHADERS_DIR])
    ng_obj = usc.build_compute_shader_object(
        "NoiseGen",
        [{"name": "GenerateNoise3D", "dxbc": ng_cs, "thread_group": [4, 4, 4]}],
    )

    # 5. HypersonicFlowField.compute (Vessel-Local 3D SDF + 48-Slice Physics Wake Solver)
    print("  [5/5] HypersonicFlowField.compute ...")
    hf_src = read_text(os.path.join(SHADERS_DIR, "HypersonicFlowField.compute"))
    k_vox  = usc.compile_hlsl(hf_src, "VoxelizeHull3D", "cs_5_0", include_dirs=[SHADERS_DIR])
    k_jfa  = usc.compile_hlsl(hf_src, "StepJFA3D", "cs_5_0", include_dirs=[SHADERS_DIR])
    k_fin  = usc.compile_hlsl(hf_src, "FinalizeSDF3D", "cs_5_0", include_dirs=[SHADERS_DIR])
    k_sm   = usc.compile_hlsl(hf_src, "SmoothNormal3D", "cs_5_0", include_dirs=[SHADERS_DIR])
    k_adv  = usc.compile_hlsl(hf_src, "AdvectWakeSlice", "cs_5_0", include_dirs=[SHADERS_DIR])
    k_diag = usc.compile_hlsl(hf_src, "CopyDiagSlice", "cs_5_0", include_dirs=[SHADERS_DIR])

    hf_obj = usc.build_compute_shader_object(
        "HypersonicFlowField",
        [
            {"name": "VoxelizeHull3D",  "dxbc": k_vox,  "thread_group": [4, 4, 4]},
            {"name": "StepJFA3D",       "dxbc": k_jfa,  "thread_group": [4, 4, 4]},
            {"name": "FinalizeSDF3D",   "dxbc": k_fin,  "thread_group": [4, 4, 4]},
            {"name": "SmoothNormal3D",  "dxbc": k_sm,   "thread_group": [4, 4, 4]},
            {"name": "AdvectWakeSlice", "dxbc": k_adv,  "thread_group": [8, 8, 1]},
            {"name": "CopyDiagSlice",   "dxbc": k_diag, "thread_group": [8, 8, 1]},
        ],
    )

    size = usc.pack_unityfs_bundle(
        "volumetricplasma",
        [
            {"asset_path": "assets/shaders/windwardcapture.shader", "class_id": 48, "obj": wc_shader},
            {"asset_path": "assets/shaders/volumetricplasmaraymarch.shader", "class_id": 48, "obj": rm_shader},
            {"asset_path": "assets/shaders/reentrytrail.shader", "class_id": 48, "obj": rt_shader},
            {"asset_path": "assets/shaders/noisegen.compute", "class_id": 72, "obj": ng_obj},
            {"asset_path": "assets/shaders/hypersonicflowfield.compute", "class_id": 72, "obj": hf_obj},
        ],
        OUT_BUNDLE,
    )
    print(f"=== SUCCESS: Wrote {OUT_BUNDLE} ({size:,} bytes) ===")


if __name__ == "__main__":
    main()

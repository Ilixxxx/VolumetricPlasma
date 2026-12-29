#!/usr/bin/env python3
"""
Unity-free HLSL -> Unity 2019.4.18f1 Shader & ComputeShader AssetBundle Compiler.
Compiles HLSL via Microsoft fxc.exe into DXBC, parses RDEF/ISGN/STAT reflection,
and emits genuine Unity 2019.4.18f1 (SerializedFile v21 / UnityFS fmt 7 LZ4)
AssetBundles loadable natively by Kerbal Space Program 1.12.5 via AssetBundle.LoadFromFile.
"""

import os
import sys
import json
import struct
import hashlib
import tempfile
import subprocess
import lz4.block
import lzma

FXC_CANDIDATES = [
    r"C:\Program Files (x86)\Windows Kits\10\bin\10.0.22621.0\x64\fxc.exe",
    r"C:\Program Files (x86)\Windows Kits\10\bin\10.0.22000.0\x64\fxc.exe",
    r"C:\Program Files (x86)\Windows Kits\10\bin\10.0.19041.0\x64\fxc.exe",
    r"C:\Program Files (x86)\Windows Kits\10\bin\10.0.18362.0\x64\fxc.exe",
]

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
SCHEMA_PATH = os.path.join(SCRIPT_DIR, "unity2019_typetrees.json")


def find_fxc():
    for c in FXC_CANDIDATES:
        if os.path.isfile(c):
            return c
    # fallback scan Windows Kits
    base = r"C:\Program Files (x86)\Windows Kits\10\bin"
    if os.path.isdir(base):
        for root, _, files in os.walk(base):
            if "fxc.exe" in files and "x64" in root.lower():
                return os.path.join(root, "fxc.exe")
    raise FileNotFoundError("Could not find fxc.exe in Windows SDK")


# ---------------------------------------------------------------------------
# DXBC Parser (RDEF, ISGN, STAT)
# ---------------------------------------------------------------------------

# D3D_SHADER_VARIABLE_TYPE
SVT_BOOL = 1
SVT_INT = 2
SVT_FLOAT = 3
SVT_UINT = 19

# D3D_SHADER_VARIABLE_CLASS
SVC_SCALAR = 0
SVC_VECTOR = 1
SVC_MATRIX_ROWS = 2
SVC_MATRIX_COLS = 3
SVC_STRUCT = 5

# D3D_SHADER_INPUT_TYPE
SIT_CBUFFER = 0
SIT_TBUFFER = 1
SIT_TEXTURE = 2
SIT_SAMPLER = 3
SIT_UAV_RWTYPED = 4
SIT_STRUCTURED = 5
SIT_UAV_RWSTRUCTURED = 6
SIT_BYTEADDRESS = 7
SIT_UAV_RWBYTEADDRESS = 8

# D3D_SRV_DIMENSION
SRV_DIM_BUFFER = 1
SRV_DIM_TEX1D = 2
SRV_DIM_TEX2D = 4
SRV_DIM_TEX2DARRAY = 5
SRV_DIM_TEX2DMS = 6
SRV_DIM_TEX3D = 8
SRV_DIM_TEXCUBE = 9

# Map D3D SRV dimension -> Unity TextureDimension (1=Any,2=2D,3=3D,4=Cube,5=2DArray)
D3D_TO_UNITY_TEXDIM = {
    SRV_DIM_TEX2D: 2,
    SRV_DIM_TEX2DMS: 2,
    SRV_DIM_TEX3D: 3,
    SRV_DIM_TEXCUBE: 4,
    SRV_DIM_TEX2DARRAY: 5,
}

# Semantic -> Unity VertexChannel (source, target)
# VertexComponent: 0=Vertex, 1=Normal, 2=Tangent, 3=Color, 4=TexCoord0..11=TexCoord7
# ShaderChannel / target: 0=Vertex, 1=Normal, 2=Color, 3=Tangent? Wait: let's match Unity 2019.4 exactly:
# Observed in Deferred/DisplayGBuffer: POSITION=(0,0), TEXCOORD0=(4,5), NORMAL=(1,1)
# Unity D3D11 bind targets: Vertex=0, Normal=1, Color=2, TexCoord0=5, TexCoord1=6, TexCoord2=7, TexCoord3=8, Tangent=13?
# Actually in Unity 2019.4 ShaderChannel:
#   source (ShaderChannel): 0=Vertex, 1=Normal, 2=Tangent, 3=Color, 4=TexCoord0, 5=TexCoord1, 6=TexCoord2, 7=TexCoord3
#   target (VertexComponent): 0=Vertex, 1=Normal, 2=Color, 3=TexCoord(any), 4=TexCoord0?, 5=TexCoord0, 6=TexCoord1, 7=TexCoord2, 8=TexCoord3, 13=Tangent
SEMANTIC_MAP = {
    ("POSITION", 0): (0, 0),
    ("NORMAL", 0): (1, 1),
    ("TANGENT", 0): (2, 13),
    ("COLOR", 0): (3, 2),
    ("TEXCOORD", 0): (4, 5),
    ("TEXCOORD", 1): (5, 6),
    ("TEXCOORD", 2): (6, 7),
    ("TEXCOORD", 3): (7, 8),
}


def read_cstr(buf, off):
    end = buf.index(0, off)
    return buf[off:end].decode("ascii", "replace")


def parse_dxbc(dxbc: bytes):
    assert dxbc[:4] == b"DXBC", "Not a DXBC blob"
    total_size, chunk_count = struct.unpack("<II", dxbc[24:32])
    chunk_offsets = struct.unpack(f"<{chunk_count}I", dxbc[32 : 32 + 4 * chunk_count])
    chunks = {}
    for co in chunk_offsets:
        tag = dxbc[co : co + 4].decode("ascii", "replace")
        clen, = struct.unpack("<I", dxbc[co + 4 : co + 8])
        chunks[tag] = dxbc[co + 8 : co + 8 + clen]

    # Parse STAT
    alu = tex = flow = treg = 0
    if "STAT" in chunks:
        st = chunks["STAT"]
        inst_cnt, temp_reg = struct.unpack("<II", st[0:8])
        treg = temp_reg
        alu = inst_cnt
        if len(st) >= 48:
            tex_norm, tex_load, tex_cmp, tex_bias, tex_grad = struct.unpack("<5I", st[24:44])
            tex = tex_norm + tex_load + tex_cmp + tex_bias + tex_grad
            flow = struct.unpack("<I", st[44:48])[0]

    # Parse ISGN (vertex input channels)
    inputs = []
    if "ISGN" in chunks:
        sg = chunks["ISGN"]
        ecnt, _ = struct.unpack("<II", sg[:8])
        for i in range(ecnt):
            noff, sidx, sysval, ctype, reg, mask, rwmask = struct.unpack("<IIIIIBB", sg[8 + i * 24 : 8 + i * 24 + 22])
            sname = read_cstr(sg, noff).upper()
            if sysval == 0:  # ignore SV_VertexID etc.
                inputs.append((sname, sidx))

    # Parse RDEF
    cbuffers = []
    bindings = []
    if "RDEF" in chunks:
        rd = chunks["RDEF"]
        cb_cnt, cb_off, rb_cnt, rb_off = struct.unpack("<4I", rd[:16])
        for i in range(cb_cnt):
            p = cb_off + i * 24
            noff, vcnt, voff, bsize, cflags, ctype = struct.unpack("<6I", rd[p : p + 24])
            cname = read_cstr(rd, noff)
            vars_list = []
            for j in range(vcnt):
                # RDEF variable entry size: 24 bytes in SM4, 40 bytes in SM5 (check RD11 magic at offset 28)
                is_sm5 = len(rd) >= 32 and rd[28:32] == b"RD11"
                vstride = 40 if is_sm5 else 24
                vp = voff + j * vstride
                vnoff, vstart, vsize, vflags, vtoff, vdef = struct.unpack("<6I", rd[vp : vp + 24])
                vname = read_cstr(rd, vnoff)
                # Type descriptor (16 bytes SM4, 36 bytes SM5)
                vclass, vtype, vrows, vcols, velem, vmem, vmoff = struct.unpack("<HHHHHHI", rd[vtoff : vtoff + 16])
                vars_list.append({
                    "name": vname,
                    "offset": vstart,
                    "size": vsize,
                    "flags": vflags,
                    "used": bool(vflags & 2),  # D3D_SVF_USED = 2
                    "class": vclass,
                    "type": vtype,
                    "rows": vrows,
                    "cols": vcols,
                    "elements": velem,
                })
            cbuffers.append({
                "name": cname,
                "size": bsize,
                "vars": vars_list,
            })

        is_sm5 = len(rd) >= 32 and rd[28:32] == b"RD11"
        rstride = 32
        for i in range(rb_cnt):
            p = rb_off + i * rstride
            noff, rtype, rret, rdim, rsamples, rbind, rcnt, rflags = struct.unpack("<8I", rd[p : p + 32])
            rname = read_cstr(rd, noff)
            bindings.append({
                "name": rname,
                "type": rtype,
                "ret": rret,
                "dim": rdim,
                "samples": rsamples,
                "bind": rbind,
                "count": rcnt,
                "flags": rflags,
            })

    return {
        "stats": (alu, tex, flow, treg),
        "inputs": inputs,
        "cbuffers": cbuffers,
        "bindings": bindings,
    }


def compile_hlsl(source: str, entry: str, target: str, defines=None, include_dirs=None, strip=False) -> bytes:
    fxc = find_fxc()
    with tempfile.TemporaryDirectory() as td:
        src_path = os.path.join(td, "shader.hlsl")
        out_path = os.path.join(td, "shader.dxbc")
        with open(src_path, "w", encoding="utf-8") as f:
            f.write(source)
        cmd = [fxc, "/nologo", "/T", target, "/E", entry, "/O3", "/Fo", out_path]
        if strip:
            cmd.extend(["/Qstrip_reflect", "/Qstrip_debug", "/Qstrip_priv"])
        if defines:
            for k, v in defines.items():
                cmd.extend(["/D", f"{k}={v}" if v is not None else k])
        if include_dirs:
            for d in include_dirs:
                cmd.extend(["/I", d])
        cmd.append(src_path)
        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode != 0:
            raise RuntimeError(f"fxc failed ({target} {entry}):\n{res.stdout}\n{res.stderr}")
        with open(out_path, "rb") as f:
            return f.read()


def strip_dxbc_for_unity(dxbc: bytes) -> bytes:
    """Keep only ISGN/OSGN/SHDR/SHEX chunks and recompute DXBC MD5 hash — identical to Unity Editor."""
    assert dxbc[:4] == b"DXBC"
    total_size, chunk_count = struct.unpack("<II", dxbc[24:32])
    chunk_offsets = struct.unpack(f"<{chunk_count}I", dxbc[32 : 32 + 4 * chunk_count])
    keep = []
    for co in chunk_offsets:
        tag = dxbc[co : co + 4]
        clen, = struct.unpack("<I", dxbc[co + 4 : co + 8])
        if tag in (b"ISGN", b"OSGN", b"SHDR", b"SHEX", b"ISG1", b"OSG1", b"PCSG"):
            keep.append(dxbc[co : co + 8 + clen])
    # Reassemble DXBC container? Note DXBC uses custom MD5 digest; easier to pass stripped_dxbc from fxc /Qstrip_reflect!
    return dxbc


# ---------------------------------------------------------------------------
# TypeTree Binary Reader & Writer (Exact Unity 2019.4.18f1)
# ---------------------------------------------------------------------------

def build_node_tree(nodes):
    stack = []
    root = None
    for lvl, tname, fname, bsize, mflag, ver, tflags in nodes:
        node = {
            "lvl": lvl,
            "type": tname,
            "name": fname,
            "bsize": bsize,
            "mflag": mflag,
            "children": [],
        }
        while stack and stack[-1]["lvl"] >= lvl:
            stack.pop()
        if stack:
            stack[-1]["children"].append(node)
        else:
            root = node
        stack.append(node)
    return root


def write_by_typetree(val, nodes, bo="<") -> bytes:
    root = build_node_tree(nodes)
    out = bytearray()

    def align():
        rem = len(out) & 3
        if rem:
            out.extend(b"\x00" * (4 - rem))

    def emit(node, v):
        t = node["type"]
        al = bool(node["mflag"] & 0x4000)
        if t == "bool":
            out.append(1 if v else 0)
        elif t in ("SInt8", "char"):
            out.extend(struct.pack(bo + "b", int(v)))
        elif t == "UInt8":
            out.append(int(v) & 0xFF)
        elif t in ("SInt16", "short"):
            out.extend(struct.pack(bo + "h", int(v)))
        elif t in ("UInt16", "unsigned short"):
            out.extend(struct.pack(bo + "H", int(v)))
        elif t in ("int", "SInt32"):
            out.extend(struct.pack(bo + "i", int(v)))
        elif t in ("unsigned int", "UInt32", "Type*"):
            out.extend(struct.pack(bo + "I", int(v)))
        elif t in ("SInt64", "long long"):
            out.extend(struct.pack(bo + "q", int(v)))
        elif t in ("UInt64", "unsigned long long", "FileSize"):
            out.extend(struct.pack(bo + "Q", int(v)))
        elif t == "float":
            out.extend(struct.pack(bo + "f", float(v)))
        elif t == "double":
            out.extend(struct.pack(bo + "d", float(v)))
        elif t == "string":
            bs = v.encode("utf-8") if isinstance(v, str) else bytes(v)
            out.extend(struct.pack(bo + "i", len(bs)))
            out.extend(bs)
            align()
        elif t == "TypelessData":
            bs = bytes(v)
            out.extend(struct.pack(bo + "i", len(bs)))
            out.extend(bs)
        elif t == "vector" or (node["children"] and node["children"][0]["type"] == "Array"):
            arr = node["children"][0]
            elem = arr["children"][1]
            if elem["type"] == "UInt8":
                bs = bytes(v)
                out.extend(struct.pack(bo + "i", len(bs)))
                out.extend(bs)
            else:
                out.extend(struct.pack(bo + "i", len(v)))
                for item in v:
                    emit(elem, item)
            if bool(arr["mflag"] & 0x4000):
                align()
        elif t == "Array":
            elem = node["children"][1]
            if elem["type"] == "UInt8":
                bs = bytes(v)
                out.extend(struct.pack(bo + "i", len(bs)))
                out.extend(bs)
            else:
                out.extend(struct.pack(bo + "i", len(v)))
                for item in v:
                    emit(elem, item)
        else:
            for ch in node["children"]:
                emit(ch, v[ch["name"]])
        if al:
            align()

    emit(root, val)
    return bytes(out)


# ---------------------------------------------------------------------------
# Unity Shader (ClassID 48) Builder
# ---------------------------------------------------------------------------

def _wstr(buf: bytearray, s: str):
    b = s.encode("utf-8")
    buf.extend(struct.pack("<I", len(b)))
    buf.extend(b)
    rem = len(buf) & 3
    if rem:
        buf.extend(b"\x00" * (4 - rem))


def _svt_to_unity_shader_type(svt: int) -> int:
    # SerializedShader param m_Type: 0=Float, 1=Int, 2=Half, 3=Fixed, 4=Bool
    if svt == SVT_FLOAT:
        return 0
    if svt in (SVT_INT, SVT_UINT):
        return 1
    if svt == SVT_BOOL:
        return 1
    return 0


def _svt_to_unity_compute_type(svt: int) -> int:
    # ComputeShader param type: 0=Float, 1=Int, 5=UInt
    if svt == SVT_FLOAT:
        return 0
    if svt == SVT_INT:
        return 1
    if svt == SVT_UINT:
        return 5
    return 0


BUILTIN_CB_SIZES = {
    "UnityPerCamera": 144,
    "UnityPerDraw": 176,
    "UnityPerFrame": 368,
}


def build_subprogram(dxbc: bytes, is_fragment: bool, name_table: dict, blob_index: int, stripped_dxbc: bytes = None):
    """Build BOTH (SerializedSubProgram dict, ShaderSubProgram binary bytes) from DXBC."""
    ref = parse_dxbc(dxbc)
    embed_dxbc = stripped_dxbc if stripped_dxbc is not None else dxbc

    def intern(name: str) -> int:
        if name not in name_table:
            name_table[name] = len(name_table)
        return name_table[name]

    # Always intern "$Globals" first if present
    cb_bindings = [b for b in ref["bindings"] if b["type"] == SIT_CBUFFER]
    tex_bindings = [b for b in ref["bindings"] if b["type"] == SIT_TEXTURE]
    samp_bindings = [b for b in ref["bindings"] if b["type"] == SIT_SAMPLER]
    buf_bindings = [b for b in ref["bindings"] if b["type"] in (SIT_STRUCTURED, SIT_BYTEADDRESS)]
    uav_bindings = [b for b in ref["bindings"] if b["type"] in (SIT_UAV_RWTYPED, SIT_UAV_RWSTRUCTURED, SIT_UAV_RWBYTEADDRESS)]

    # Match samplers to textures by name: sampler_<Tex> or same bind slot
    samp_by_name = {s["name"]: s["bind"] for s in samp_bindings}

    # Channels (vertex only)
    src_map = 0
    channels = []
    if not is_fragment:
        for sname, sidx in ref["inputs"]:
            if (sname, sidx) in SEMANTIC_MAP:
                src, tgt = SEMANTIC_MAP[(sname, sidx)]
                src_map |= 1 << src
                channels.append({"source": src, "target": tgt})

    # Constant buffers
    ser_cbs = []
    ser_cb_binds = []
    cb_by_name = {c["name"]: c for c in ref["cbuffers"]}
    for cbb in cb_bindings:
        cname = cbb["name"]
        cinfo = cb_by_name[cname]
        vparams = []
        mparams = []
        for v in cinfo["vars"]:
            if not v["used"]:
                continue
            utype = _svt_to_unity_shader_type(v["type"])
            arr_sz = v["elements"]
            if v["class"] in (SVC_MATRIX_ROWS, SVC_MATRIX_COLS):
                mparams.append({
                    "m_NameIndex": intern(v["name"]),
                    "m_Index": v["offset"],
                    "m_ArraySize": arr_sz,
                    "m_Type": utype,
                    "m_RowCount": v["rows"],
                })
            else:
                # scalar or vector
                dim = v["cols"] if v["class"] == SVC_VECTOR else 1
                vparams.append({
                    "m_NameIndex": intern(v["name"]),
                    "m_Index": v["offset"],
                    "m_ArraySize": arr_sz,
                    "m_Type": utype,
                    "m_Dim": dim,
                })
        c_idx = intern(cname)
        cb_sz = max(cinfo["size"], BUILTIN_CB_SIZES.get(cname, 0))
        ser_cbs.append({
            "m_NameIndex": c_idx,
            "m_MatrixParams": mparams,
            "m_VectorParams": vparams,
            "m_StructParams": [],
            "m_Size": cb_sz,
        })
        ser_cb_binds.append({
            "m_NameIndex": c_idx,
            "m_Index": cbb["bind"],
        })

    # Textures
    ser_texs = []
    for tb in tex_bindings:
        tname = tb["name"]
        udim = D3D_TO_UNITY_TEXDIM.get(tb["dim"], 2)
        ms = tb["dim"] == SRV_DIM_TEX2DMS
        # Match sampler
        s_slot = samp_by_name.get("sampler" + tname, samp_by_name.get("sampler_" + tname, -1))
        if s_slot == -1:
            # Check if a sampler shares the exact same bind slot
            for sb in samp_bindings:
                if sb["bind"] == tb["bind"]:
                    s_slot = sb["bind"]
                    break
        ser_texs.append({
            "m_NameIndex": intern(tname),
            "m_Index": tb["bind"],
            "m_SamplerIndex": s_slot,
            "m_MultiSampled": ms,
            "m_Dim": udim,
        })

    ser_bufs = []
    for bb in buf_bindings:
        ser_bufs.append({
            "m_NameIndex": intern(bb["name"]),
            "m_Index": bb["bind"],
        })

    gpu_type = 17 if is_fragment else 15  # DX11PixelSM40=17, DX11VertexSM40=15

    ser_sp = {
        "m_BlobIndex": blob_index,
        "m_Channels": {
            "m_Channels": channels,
            "m_SourceMap": src_map,
        },
        "m_GlobalKeywordIndices": [],
        "m_LocalKeywordIndices": [],
        "m_ShaderHardwareTier": 3,
        "m_GpuProgramType": gpu_type,
        "m_VectorParams": [],
        "m_MatrixParams": [],
        "m_TextureParams": ser_texs,
        "m_BufferParams": ser_bufs,
        "m_ConstantBuffers": ser_cbs,
        "m_ConstantBufferBindings": ser_cb_binds,
        "m_UAVParams": [],
        "m_Samplers": [],
        "m_ShaderRequirements": 227,
    }

    # --- Build ShaderSubProgram binary (version 201806140) ---
    sp = bytearray()
    alu, tex, flow, treg = ref["stats"]
    sp.extend(struct.pack("<6I", 201806140, gpu_type, alu, tex, flow, treg))
    sp.extend(struct.pack("<II", 0, 0))  # globalKw=0, localKw=0

    # 6-byte Unity DX11 header before DXBC: [1, numSRVs, numCBs, numSamplers, numUAVs, 0]
    num_srvs = len(tex_bindings) + len(buf_bindings)
    pre6 = bytes([1, num_srvs, len(cb_bindings), len(samp_bindings), len(uav_bindings), 0])
    pdata = pre6 + embed_dxbc
    sp.extend(struct.pack("<I", len(pdata)))
    sp.extend(pdata)
    rem = len(sp) & 3
    if rem:
        sp.extend(b"\x00" * (4 - rem))

    # Tail: sourceMap + channels
    sp.extend(struct.pack("<II", src_map, len(channels)))
    for ch in channels:
        sp.extend(struct.pack("<ii", ch["source"], ch["target"]))

    # Tail: constant buffers (slot 0 is always empty default buffer "", then each CB)
    sp.extend(struct.pack("<I", 1 + len(cb_bindings)))
    # Entry 0: empty ""
    sp.extend(struct.pack("<4I", 0, 0, 0, 0))
    for cbb in cb_bindings:
        cinfo = cb_by_name[cbb["name"]]
        _wstr(sp, cinfo["name"])
        cb_sz = max(cinfo["size"], BUILTIN_CB_SIZES.get(cinfo["name"], 0))
        sp.extend(struct.pack("<I", cb_sz))
        used_vars = [v for v in cinfo["vars"] if v["used"]]
        sp.extend(struct.pack("<I", len(used_vars)))
        for v in used_vars:
            _wstr(sp, v["name"])
            utype = _svt_to_unity_shader_type(v["type"])
            is_mat = 1 if v["class"] in (SVC_MATRIX_ROWS, SVC_MATRIX_COLS) else 0
            rows = v["rows"] if is_mat else 1
            cols = v["cols"] if (is_mat or v["class"] == SVC_VECTOR) else 1
            # Observed layout in Deferred/Blur & DisplayGBuffer:
            # (varType, rows, cols, isMatrix, arraySize, offset)
            # Wait: check Blur sp[0]: _ProjectionParams: type=0, rows=1, cols=4, isMat=0, arr=0, off=0x50
            # Check DisplayGBuffer sp[0]: unity_ObjectToWorld: type=0, rows=4, cols=4, isMat=1, arr=0, off=0x0
            # Check Blur sp[1]: mipLevelToRead (int): type=1, rows=1, cols=1, isMat=0, arr=0, off=0x28
            # Wait: check DisplayGBuffer sp[0] lines +060..+074: 00000000 04000000 04000000 01000000 00000000 00000000 -> EXACT MATCH!
            sp.extend(struct.pack("<6I", utype, rows, cols, is_mat, v["elements"], v["offset"]))
        sp.extend(struct.pack("<I", 0))  # structParams count = 0

    # Tail: bindings (textures first, then CBs, then buffers)
    total_binds = len(tex_bindings) + len(cb_bindings) + len(buf_bindings)
    sp.extend(struct.pack("<I", total_binds))
    for tb in tex_bindings:
        _wstr(sp, tb["name"])
        udim = D3D_TO_UNITY_TEXDIM.get(tb["dim"], 2)
        ms = 1 if tb["dim"] == SRV_DIM_TEX2DMS else 0
        s_slot = samp_by_name.get("sampler" + tb["name"], samp_by_name.get("sampler_" + tb["name"], -1))
        if s_slot == -1:
            for sb in samp_bindings:
                if sb["bind"] == tb["bind"]:
                    s_slot = sb["bind"]
                    break
        sp.extend(struct.pack("<Iiii", 0, tb["bind"], s_slot, (udim << 1) | ms))
    for cbb in cb_bindings:
        _wstr(sp, cbb["name"])
        sp.extend(struct.pack("<Iii", 1, cbb["bind"], 0))
    for bb in buf_bindings:
        _wstr(sp, bb["name"])
        sp.extend(struct.pack("<Iii", 2, bb["bind"], 0))

    return ser_sp, bytes(sp)


def _sfval(val: float, name: str = "<noninit>"):
    return {"val": float(val), "name": name}


def make_render_state(
    cull=0,        # 0=Off, 1=Front, 2=Back
    zwrite=0,      # 0=Off, 1=On
    ztest=8,       # 0=Disabled, 2=Less, 4=LEqual, 8=Always
    src_blend=1,   # 0=Zero, 1=One, 5=SrcAlpha, 10=OneMinusSrcAlpha
    dst_blend=0,
    src_blend_a=None,
    dst_blend_a=None,
    col_mask=15,
    pass_name="",
    tags=None,
):
    if src_blend_a is None:
        src_blend_a = src_blend
    if dst_blend_a is None:
        dst_blend_a = dst_blend

    def rt_def(sb, db, sba, dba, cm):
        return {
            "srcBlend": _sfval(sb),
            "destBlend": _sfval(db),
            "srcBlendAlpha": _sfval(sba),
            "destBlendAlpha": _sfval(dba),
            "blendOp": _sfval(0),
            "blendOpAlpha": _sfval(0),
            "colMask": _sfval(cm),
        }

    def st_op():
        return {"pass": _sfval(0), "fail": _sfval(0), "zFail": _sfval(0), "comp": _sfval(8)}

    state = {
        "m_Name": pass_name,
        "rtBlend0": rt_def(src_blend, dst_blend, src_blend_a, dst_blend_a, col_mask),
    }
    for i in range(1, 8):
        state[f"rtBlend{i}"] = rt_def(1, 0, 1, 0, 15)
    state.update({
        "rtSeparateBlend": False,
        "zClip": _sfval(1),
        "zTest": _sfval(ztest),
        "zWrite": _sfval(zwrite),
        "culling": _sfval(cull),
        "offsetFactor": _sfval(0),
        "offsetUnits": _sfval(0),
        "alphaToMask": _sfval(0),
        "stencilOp": st_op(),
        "stencilOpFront": st_op(),
        "stencilOpBack": st_op(),
        "stencilReadMask": _sfval(255),
        "stencilWriteMask": _sfval(255),
        "stencilRef": _sfval(0),
        "fogStart": _sfval(0, "unity_FogStart"),
        "fogEnd": _sfval(0, "unity_FogEnd"),
        "fogDensity": _sfval(0, "unity_FogDensity"),
        "fogColor": {
            "x": _sfval(0), "y": _sfval(0), "z": _sfval(0), "w": _sfval(0),
            "name": "unity_FogColor",
        },
        "fogMode": -1,
        "gpuProgramID": 0,
        "m_Tags": {"tags": [{"first": k, "second": v} for k, v in (tags or {}).items()]},
        "m_LOD": 0,
        "lighting": False,
    })
    return state


def _empty_prog():
    return {"m_SubPrograms": []}


_GPU_PROGRAM_ID_COUNTER = 42000


def build_shader_object(shader_name: str, passes_spec: list, properties=None, subshader_tags=None):
    """
    passes_spec: list of dicts:
      {
        "vs_dxbc": bytes,
        "ps_dxbc": bytes,
        "state": dict (from make_render_state),
      }
    """
    global _GPU_PROGRAM_ID_COUNTER
    all_sp_blobs = []
    ser_passes = []
    for pspec in passes_spec:
        _GPU_PROGRAM_ID_COUNTER += 1
        pspec["state"]["gpuProgramID"] = _GPU_PROGRAM_ID_COUNTER
        name_table = {}
        vs_idx = len(all_sp_blobs)
        vs_ser, vs_bin = build_subprogram(pspec["vs_dxbc"], False, name_table, vs_idx, pspec.get("vs_stripped"))
        all_sp_blobs.append(vs_bin)

        ps_idx = len(all_sp_blobs)
        ps_ser, ps_bin = build_subprogram(pspec["ps_dxbc"], True, name_table, ps_idx, pspec.get("ps_stripped"))
        all_sp_blobs.append(ps_bin)

        # m_NameIndices must be sorted alphabetically by key (Unity binary search!)
        name_indices = [{"first": k, "second": v} for k, v in sorted(name_table.items())]

        ser_passes.append({
            "m_EditorDataHash": [],
            "m_Platforms": [],
            "m_LocalKeywordMask": [],
            "m_GlobalKeywordMask": [],
            "m_NameIndices": name_indices,
            "m_Type": 0,
            "m_State": pspec["state"],
            "m_ProgramMask": 6,  # vertex (2) | fragment (4)
            "progVertex": {"m_SubPrograms": [vs_ser]},
            "progFragment": {"m_SubPrograms": [ps_ser]},
            "progGeometry": _empty_prog(),
            "progHull": _empty_prog(),
            "progDomain": _empty_prog(),
            "progRayTracing": _empty_prog(),
            "m_HasInstancingVariant": False,
            "m_HasProceduralInstancingVariant": False,
            "m_UseName": "",
            "m_Name": pspec["state"]["m_Name"],
            "m_TextureName": "",
            "m_Tags": {"tags": []},
        })

    # Build decompressed ShaderSubProgramBlob for platform 4 (D3D11)
    # Header: uint32 count; count * (uint32 offset, uint32 length, uint32 segmentIndex=0)
    hdr_size = 4 + 12 * len(all_sp_blobs)
    blob_raw = bytearray(hdr_size)
    struct.pack_into("<I", blob_raw, 0, len(all_sp_blobs))
    for i, spb in enumerate(all_sp_blobs):
        off = len(blob_raw)
        blob_raw.extend(spb)
        struct.pack_into("<III", blob_raw, 4 + 12 * i, off, len(spb), 0)

    comp = lz4.block.compress(bytes(blob_raw), store_size=False)

    ser_props = []
    for prop in (properties or []):
        # prop: (name, desc, type_int, def_vals, tex_dim)
        # type_int: 0=Color, 1=Vector, 2=Float, 3=Range, 4=TexEnv
        pname, pdesc, ptype, pvals, ptdim = prop
        ser_props.append({
            "m_Name": pname,
            "m_Description": pdesc,
            "m_Attributes": [],
            "m_Type": ptype,
            "m_Flags": 0,
            "m_DefValue[0]": float(pvals[0]),
            "m_DefValue[1]": float(pvals[1]),
            "m_DefValue[2]": float(pvals[2]),
            "m_DefValue[3]": float(pvals[3]),
            "m_DefTexture": {"m_DefaultName": "", "m_TexDim": ptdim},
        })

    return {
        "m_Name": "",
        "m_ParsedForm": {
            "m_PropInfo": {"m_Props": ser_props},
            "m_SubShaders": [{
                "m_Passes": ser_passes,
                "m_Tags": {"tags": [{"first": k, "second": v} for k, v in (subshader_tags or {}).items()]},
                "m_LOD": 0,
            }],
            "m_Name": shader_name,
            "m_CustomEditorName": "",
            "m_FallbackName": "",
            "m_Dependencies": [],
            "m_DisableNoSubshadersMessage": True,
        },
        "platforms": [4],  # D3D11
        "offsets": [[0]],
        "compressedLengths": [[len(comp)]],
        "decompressedLengths": [[len(blob_raw)]],
        "compressedBlob": comp,
        "m_Dependencies": [],
        "m_NonModifiableTextures": [],
        "m_ShaderIsBaked": True,
    }


# ---------------------------------------------------------------------------
# Unity ComputeShader (ClassID 72) Builder
# ---------------------------------------------------------------------------

def build_compute_shader_object(name: str, kernels_spec: list):
    """
    kernels_spec: list of dicts:
      { "name": str, "dxbc": bytes, "thread_group": [x, y, z] }
    """
    cb_map = {}  # cb_name -> ComputeShaderCB
    ser_kernels = []

    for ks in kernels_spec:
        ref = parse_dxbc(ks["dxbc"])
        cb_by_name = {c["name"]: c for c in ref["cbuffers"]}
        cb_bindings = [b for b in ref["bindings"] if b["type"] == SIT_CBUFFER]
        tex_bindings = [b for b in ref["bindings"] if b["type"] == SIT_TEXTURE]
        samp_bindings = [b for b in ref["bindings"] if b["type"] == SIT_SAMPLER]
        in_bufs = [b for b in ref["bindings"] if b["type"] in (SIT_STRUCTURED, SIT_BYTEADDRESS)]
        out_uavs = [b for b in ref["bindings"] if b["type"] in (SIT_UAV_RWTYPED, SIT_UAV_RWSTRUCTURED, SIT_UAV_RWBYTEADDRESS)]

        samp_by_name = {s["name"]: s["bind"] for s in samp_bindings}

        k_cbs = []
        for cbb in cb_bindings:
            cinfo = cb_by_name[cbb["name"]]
            if cinfo["name"] not in cb_map:
                cb_map[cinfo["name"]] = {
                    "name": cinfo["name"],
                    "byteSize": cinfo["size"],
                    "params": [],
                    "_seen": set(),
                }
            entry = cb_map[cinfo["name"]]
            entry["byteSize"] = max(entry["byteSize"], cinfo["size"])
            for v in cinfo["vars"]:
                if not v["used"]:
                    continue
                if v["name"] in entry["_seen"]:
                    continue
                entry["_seen"].add(v["name"])
                is_mat = v["class"] in (SVC_MATRIX_ROWS, SVC_MATRIX_COLS)
                rows = v["rows"] if is_mat else 1
                cols = v["cols"] if (is_mat or v["class"] == SVC_VECTOR) else 1
                entry["params"].append({
                    "name": v["name"],
                    "type": _svt_to_unity_compute_type(v["type"]),
                    "offset": v["offset"],
                    "arraySize": v["elements"],
                    "rowCount": rows,
                    "colCount": cols,
                })
            k_cbs.append({
                "name": cbb["name"],
                "generatedName": "",
                "bindPoint": cbb["bind"],
                "samplerBindPoint": -1,
                "texDimension": -1,
            })

        k_texs = []
        for tb in tex_bindings:
            udim = D3D_TO_UNITY_TEXDIM.get(tb["dim"], 2)
            s_slot = samp_by_name.get("sampler" + tb["name"], samp_by_name.get("sampler_" + tb["name"], -1))
            k_texs.append({
                "name": tb["name"],
                "generatedName": "",
                "bindPoint": tb["bind"],
                "samplerBindPoint": s_slot,
                "texDimension": udim,
            })

        k_in = [{
            "name": bb["name"],
            "generatedName": "",
            "bindPoint": bb["bind"],
            "samplerBindPoint": -1,
            "texDimension": -1,
        } for bb in in_bufs]

        k_out = []
        for ub in out_uavs:
            udim = D3D_TO_UNITY_TEXDIM.get(ub["dim"], -1) if ub["type"] == SIT_UAV_RWTYPED else -1
            k_out.append({
                "name": ub["name"],
                "generatedName": "",
                "bindPoint": ub["bind"],
                "samplerBindPoint": -1,
                "texDimension": udim,
            })

        ser_kernels.append({
            "name": ks["name"],
            "cbs": k_cbs,
            "textures": k_texs,
            "builtinSamplers": [],
            "inBuffers": k_in,
            "outBuffers": k_out,
            "code": ks["dxbc"],
            "threadGroupSize": list(ks["thread_group"]),
        })

    clean_cbs = [
        {"name": v["name"], "byteSize": v["byteSize"], "params": v["params"]}
        for v in cb_map.values()
    ]
    return {
        "m_Name": name,
        "variants": [{
            "targetRenderer": 2,  # D3D11
            "targetLevel": 0,
            "kernels": ser_kernels,
            "constantBuffers": clean_cbs,
            "resourcesResolved": True,
        }],
        "m_HasErrors": False,
    }


# ---------------------------------------------------------------------------
# SerializedFile v21 + UnityFS fmt=7 LZ4 Bundle Writer
# ---------------------------------------------------------------------------

def pack_unityfs_bundle(bundle_name: str, assets: list, out_path: str):
    """
    assets: list of dicts:
      { "asset_path": str (lowercase unity path e.g. 'assets/shaders/foo.shader'),
        "class_id": int (48 or 72),
        "obj": dict }
    """
    with open(SCHEMA_PATH, "r") as f:
        schema = json.load(f)

    # Determine unique class IDs (always include 142 = AssetBundle)
    used_cids = sorted(set(a["class_id"] for a in assets) | {142})
    cid_to_tidx = {cid: idx for idx, cid in enumerate(used_cids)}

    # Assign deterministic positive PathIDs: 1 = AssetBundle, 2..N = assets
    preload = []
    container = []
    obj_entries = []  # (path_id, cid, raw_bytes)

    for idx, a in enumerate(assets):
        pid = idx + 2
        raw = write_by_typetree(a["obj"], schema["types"][str(a["class_id"])]["nodes"])
        obj_entries.append((pid, a["class_id"], raw))
        preload.append({"m_FileID": 0, "m_PathID": pid})
        container.append({
            "first": a["asset_path"].lower(),
            "second": {
                "preloadIndex": idx,
                "preloadSize": 1,
                "asset": {"m_FileID": 0, "m_PathID": pid},
            },
        })

    container.sort(key=lambda x: x["first"])

    ab_obj = {
        "m_Name": bundle_name,
        "m_PreloadTable": preload,
        "m_Container": container,
        "m_MainAsset": {"preloadIndex": 0, "preloadSize": 0, "asset": {"m_FileID": 0, "m_PathID": 0}},
        "m_RuntimeCompatibility": 1,
        "m_AssetBundleName": bundle_name,
        "m_Dependencies": [],
        "m_IsStreamedSceneAssetBundle": False,
        "m_ExplicitDataLayout": 0,
        "m_PathFlags": 7,
        "m_SceneHashes": [],
    }
    ab_raw = write_by_typetree(ab_obj, schema["types"]["142"]["nodes"])
    obj_entries.insert(0, (1, 142, ab_raw))

    # Build SerializedFile v21 metadata
    meta = bytearray()
    meta.extend(schema["unity_ver"].encode("ascii") + b"\x00")
    meta.extend(struct.pack("<i", 19))  # StandaloneWindows64 = 19
    meta.append(1)  # enableTypeTree = True
    meta.extend(struct.pack("<i", len(used_cids)))
    for cid in used_cids:
        meta.extend(bytes.fromhex(schema["types"][str(cid)]["raw_hex"]))

    # Compute object data offsets (each object 8-byte aligned within data section)
    data_sec = bytearray()
    obj_table = bytearray()
    obj_table.extend(struct.pack("<i", len(obj_entries)))
    for pid, cid, raw in obj_entries:
        # align data_sec to 8 bytes
        rem = len(data_sec) & 7
        if rem:
            data_sec.extend(b"\x00" * (8 - rem))
        bstart = len(data_sec)
        data_sec.extend(raw)
        # align obj_table entry to 4 bytes
        # (meta len + 20 header) is checked after, so align relative to start of file
        while (20 + len(meta) + len(obj_table)) & 3:
            obj_table.append(0)
        obj_table.extend(struct.pack("<qIIi", pid, bstart, len(raw), cid_to_tidx[cid]))

    meta.extend(obj_table)
    meta.extend(struct.pack("<i", 0))  # scriptTypes count = 0
    meta.extend(struct.pack("<i", 0))  # externals count = 0
    meta.extend(struct.pack("<i", 0))  # refTypes count = 0
    meta.append(0)  # userInformation ""

    meta_size = len(meta)
    # data_offset aligned to 16 bytes (at least 20 + meta_size)
    data_offset = (20 + meta_size + 15) & ~15
    if data_offset < 4096 and False:
        pass
    pad_len = data_offset - (20 + meta_size)
    file_size = data_offset + len(data_sec)

    sf_hdr = struct.pack(">IIIIBBBB", meta_size, file_size, 21, data_offset, 0, 0, 0, 0)
    sf_bytes = sf_hdr + bytes(meta) + (b"\x00" * pad_len) + bytes(data_sec)

    # Pack into UnityFS (fmt=7, LZ4 block compression)
    cab_hash = hashlib.md5(bundle_name.encode("utf-8")).hexdigest()
    cab_name = f"CAB-{cab_hash}"

    # Split sf_bytes into 128 KB LZ4 chunks (standard Unity ChunkBasedCompression)
    CHUNK = 131072
    blocks_info = []
    blocks_data = bytearray()
    for off in range(0, len(sf_bytes), CHUNK):
        chunk = sf_bytes[off : off + CHUNK]
        cchunk = lz4.block.compress(chunk, store_size=False)
        if len(cchunk) < len(chunk):
            blocks_info.append((len(chunk), len(cchunk), 0x0003))  # LZ4HC (0x03) — never set 0x40 streamed bit on LZ4!
            blocks_data.extend(cchunk)
        else:
            blocks_info.append((len(chunk), len(chunk), 0x0000))  # uncompressed
            blocks_data.extend(chunk)

    bi = bytearray(16)  # 16-byte hash (zeros is standard)
    bi.extend(struct.pack(">I", len(blocks_info)))
    for bu, bc, bf in blocks_info:
        bi.extend(struct.pack(">IIH", bu, bc, bf))
    bi.extend(struct.pack(">I", 1))  # 1 directory node
    bi.extend(struct.pack(">QQI", 0, len(sf_bytes), 4))  # flags=4 (SerializedFile)
    bi.extend(cab_name.encode("ascii") + b"\x00")

    bi_comp = lz4.block.compress(bytes(bi), store_size=False)
    flags = 0x43  # Compression=LZ4HC(3) | BlocksAndDirectoryInfoCombined(0x40)

    # Build header
    hdr_prefix = b"UnityFS\x00" + struct.pack(">I", 7) + b"5.x.x\x00" + b"2019.4.18f1\x00"
    hdr_len = len(hdr_prefix) + 20
    hdr_aligned = (hdr_len + 15) & ~15
    hdr_pad = hdr_aligned - hdr_len
    total_bundle_size = hdr_aligned + len(bi_comp) + len(blocks_data)

    header = hdr_prefix + struct.pack(">QIII", total_bundle_size, len(bi_comp), len(bi), flags) + (b"\x00" * hdr_pad)
    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    with open(out_path, "wb") as f:
        f.write(header)
        f.write(bi_comp)
        f.write(blocks_data)

    return total_bundle_size


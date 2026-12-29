#!/usr/bin/env python3
"""Self-contained auditor for compiled Unity 2019.4.18f1 AssetBundles (UnityFS + Shaders + ComputeShaders)."""
import sys
import os
import struct
import lz4.block
import lzma

_COMMON_RAW = (
    b"AABB\x00AnimationClip\x00AnimationCurve\x00AnimationState\x00Array\x00Base\x00BitField\x00bitset\x00bool\x00char\x00"
    b"ColorRGBA\x00Component\x00data\x00deque\x00double\x00dynamic_array\x00FastPropertyName\x00first\x00float\x00Font\x00"
    b"GameObject\x00Generic Mono\x00GradientNEW\x00GUID\x00GUIStyle\x00int\x00list\x00long long\x00map\x00Matrix4x4f\x00"
    b"MdFour\x00MonoBehaviour\x00MonoScript\x00m_ByteSize\x00m_Curve\x00m_EditorClassIdentifier\x00m_EditorHideFlags\x00"
    b"m_Enabled\x00m_ExtensionPtr\x00m_GameObject\x00m_Index\x00m_IsArray\x00m_IsStatic\x00m_MetaFlag\x00m_Name\x00"
    b"m_ObjectHideFlags\x00m_PrefabInternal\x00m_PrefabParentObject\x00m_Script\x00m_StaticEditorFlags\x00m_Type\x00"
    b"m_Version\x00Object\x00pair\x00PPtr<Component>\x00PPtr<GameObject>\x00PPtr<Material>\x00PPtr<MonoBehaviour>\x00"
    b"PPtr<MonoScript>\x00PPtr<Object>\x00PPtr<Prefab>\x00PPtr<Sprite>\x00PPtr<TextAsset>\x00PPtr<Texture>\x00"
    b"PPtr<Texture2D>\x00PPtr<Transform>\x00Prefab\x00Quaternionf\x00Rectf\x00RectInt\x00RectOffset\x00second\x00set\x00"
    b"short\x00size\x00SInt16\x00SInt32\x00SInt64\x00SInt8\x00staticvector\x00string\x00TextAsset\x00TextMesh\x00"
    b"Texture\x00Texture2D\x00Transform\x00TypelessData\x00UInt16\x00UInt32\x00UInt64\x00UInt8\x00unsigned int\x00"
    b"unsigned long long\x00unsigned short\x00vector\x00Vector2f\x00Vector3f\x00Vector4f\x00m_ScriptingClassIdentifier\x00"
    b"Gradient\x00Type*\x00int2_storage\x00int3_storage\x00BoundsInt\x00m_CorrespondingSourceObject\x00m_PrefabInstance\x00"
    b"m_PrefabAsset\x00FileSize\x00Hash128\x00"
)
COMMON_STRINGS = {}
_off = 0
for _part in _COMMON_RAW.split(b"\x00"):
    if _part:
        COMMON_STRINGS[_off] = _part.decode("ascii")
        _off += len(_part) + 1


def unpack_unityfs(path):
    with open(path, "rb") as f:
        data = f.read()
    p = data.index(0) + 1
    fmt, = struct.unpack(">I", data[p : p + 4]); p += 4
    ver = data[p : data.index(0, p)].decode(); p = data.index(0, p) + 1
    eng = data[p : data.index(0, p)].decode(); p = data.index(0, p) + 1
    size, csize, usize, flags = struct.unpack(">QIII", data[p : p + 20]); p += 20
    if fmt >= 7:
        p = (p + 15) & ~15
    assert size == len(data), f"Bundle size mismatch: hdr={size} actual={len(data)}"
    comp = flags & 0x3F
    at_end = bool(flags & 0x80)
    bi_raw = data[-csize:] if at_end else data[p : p + csize]
    bp = p if at_end else p + csize
    bi = lz4.block.decompress(bi_raw, uncompressed_size=usize) if comp in (2, 3) else bi_raw
    q = 16
    nblocks, = struct.unpack(">I", bi[q : q + 4]); q += 4
    blocks = [struct.unpack(">IIH", bi[q + 10 * i : q + 10 * (i + 1)]) for i in range(nblocks)]
    q += 10 * nblocks
    nnodes, = struct.unpack(">I", bi[q : q + 4]); q += 4
    nodes = []
    for _ in range(nnodes):
        off, nsz, nfl = struct.unpack(">QQI", bi[q : q + 20]); q += 20
        z = bi.index(0, q)
        nodes.append((bi[q:z].decode(), off, nsz, nfl)); q = z + 1
    stream = bytearray()
    for bu, bc, bf in blocks:
        bcomp = bf & 0x3F
        chunk = data[bp : bp + bc]; bp += bc
        if bcomp in (2, 3):
            stream.extend(lz4.block.decompress(chunk, uncompressed_size=bu))
        elif bcomp == 1:
            filters = [lzma._decode_filter_properties(lzma.FILTER_LZMA1, chunk[:5])]
            stream.extend(lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=filters).decompress(chunk[5:], max_length=bu))
        else:
            stream.extend(chunk)
    return {"fmt": fmt, "ver": ver, "eng": eng, "nodes": nodes, "stream": bytes(stream)}


def parse_serialized_file(buf):
    meta_size, file_size, version, data_offset, endian, _, _, _ = struct.unpack(">IIIIBBBB", buf[:20])
    assert file_size == len(buf), f"SF size mismatch: {file_size} != {len(buf)}"
    bo = ">" if endian else "<"
    p = 20
    z = buf.index(0, p); unity_ver = buf[p:z].decode(); p = z + 1
    target_plat, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
    enable_tt = buf[p] != 0; p += 1
    type_count, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
    types = []
    for _ in range(type_count):
        cid, _, _ = struct.unpack(bo + "iBh", buf[p : p + 7]); p += 7
        if cid == 114:
            p += 16
        p += 16
        nodes = []
        if enable_tt:
            ncount, strbuf_len = struct.unpack(bo + "ii", buf[p : p + 8]); p += 8
            raw_nodes = []
            for _ in range(ncount):
                rn = struct.unpack(bo + "HBBIIiiI", buf[p : p + 24]); p += 24
                if version >= 19:
                    p += 8
                raw_nodes.append(rn)
            strbuf = buf[p : p + strbuf_len]; p += strbuf_len
            if version >= 21:
                dep_cnt, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4 + 4 * dep_cnt

            def get_str(o):
                if o & 0x80000000:
                    return COMMON_STRINGS[o & 0x7FFFFFFF]
                return strbuf[o : strbuf.index(0, o)].decode("utf-8", "replace")

            nodes = [(rn[1], get_str(rn[3]), get_str(rn[4]), rn[5], rn[7], rn[0], rn[2]) for rn in raw_nodes]
        types.append({"cid": cid, "nodes": nodes})
    obj_count, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
    objs = []
    for _ in range(obj_count):
        p = (p + 3) & ~3
        pid, bstart, bsize, tidx = struct.unpack(bo + "qIIi", buf[p : p + 20]); p += 20
        objs.append((pid, data_offset + bstart, bsize, types[tidx]["cid"], tidx))
    return {"version": version, "unity_ver": unity_ver, "target_plat": target_plat, "types": types, "objs": objs}


def read_by_typetree(buf, pos, nodes, bo="<"):
    stack, root = [], None
    for lvl, tname, fname, bsize, mflag, ver, tflags in nodes:
        node = {"lvl": lvl, "type": tname, "name": fname, "mflag": mflag, "children": []}
        while stack and stack[-1]["lvl"] >= lvl:
            stack.pop()
        if stack:
            stack[-1]["children"].append(node)
        else:
            root = node
        stack.append(node)

    def align(p):
        return (p + 3) & ~3

    def parse_node(node, p):
        t = node["type"]
        if t == "bool": v = buf[p] != 0; p += 1
        elif t in ("SInt8", "char"): v = struct.unpack(bo + "b", buf[p : p + 1])[0]; p += 1
        elif t == "UInt8": v = buf[p]; p += 1
        elif t in ("SInt16", "short"): v = struct.unpack(bo + "h", buf[p : p + 2])[0]; p += 2
        elif t in ("UInt16", "unsigned short"): v = struct.unpack(bo + "H", buf[p : p + 2])[0]; p += 2
        elif t in ("int", "SInt32"): v = struct.unpack(bo + "i", buf[p : p + 4])[0]; p += 4
        elif t in ("unsigned int", "UInt32", "Type*"): v = struct.unpack(bo + "I", buf[p : p + 4])[0]; p += 4
        elif t in ("SInt64", "long long"): v = struct.unpack(bo + "q", buf[p : p + 8])[0]; p += 8
        elif t in ("UInt64", "unsigned long long", "FileSize"): v = struct.unpack(bo + "Q", buf[p : p + 8])[0]; p += 8
        elif t == "float": v = struct.unpack(bo + "f", buf[p : p + 4])[0]; p += 4
        elif t == "double": v = struct.unpack(bo + "d", buf[p : p + 8])[0]; p += 8
        elif t == "string":
            n, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
            v = buf[p : p + n].decode("utf-8", "replace"); p = align(p + n)
        elif t == "TypelessData":
            n, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
            v = buf[p : p + n]; p += n
        elif t == "vector" or (node["children"] and node["children"][0]["type"] == "Array"):
            arr = node["children"][0]
            n, = struct.unpack(bo + "i", buf[p : p + 4]); p += 4
            elem = arr["children"][1]
            if elem["type"] == "UInt8":
                v = buf[p : p + n]; p += n
            else:
                v = []
                for _ in range(n):
                    ev, p = parse_node(elem, p); v.append(ev)
            if arr["mflag"] & 0x4000:
                p = align(p)
        else:
            v = {}
            for ch in node["children"]:
                cv, p = parse_node(ch, p); v[ch["name"]] = cv
        if node["mflag"] & 0x4000:
            p = align(p)
        return v, p

    return parse_node(root, pos)


def main():
    bundle_path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
        "GameData", "VolumetricPlasma", "Shaders", "VolumetricPlasma.bundle"
    )
    u = unpack_unityfs(bundle_path)
    _, off, nsz, _ = u["nodes"][0]
    buf = u["stream"][off : off + nsz]
    sf = parse_serialized_file(buf)
    print(f"Bundle: {bundle_path}")
    print(f"  UnityFS fmt={u['fmt']} eng={u['eng']} SF ver={sf['version']} plat={sf['target_plat']} objs={len(sf['objs'])}")

    for pid, bstart, bsize, cid, tidx in sf["objs"]:
        obj, endp = read_by_typetree(buf, bstart, sf["types"][tidx]["nodes"])
        assert endp - bstart == bsize, f"Size mismatch cid={cid}: {endp-bstart} != {bsize}"
        if cid == 48:
            pf = obj["m_ParsedForm"]
            passes = pf["m_SubShaders"][0]["m_Passes"]
            cl = obj["compressedLengths"][0][0]
            dl = obj["decompressedLengths"][0][0]
            raw = lz4.block.decompress(obj["compressedBlob"][:cl], uncompressed_size=dl)
            n_sp, = struct.unpack("<I", raw[:4])
            print(f"  [SHADER] {pf['m_Name']} (passes={len(passes)}, subprogs={n_sp}, decomp={dl}B)")
            for pi, pas in enumerate(passes):
                vsp = pas["progVertex"]["m_SubPrograms"][0]
                fsp = pas["progFragment"]["m_SubPrograms"][0]
                nm = {x["second"]: x["first"] for x in pas["m_NameIndices"]}
                st = pas["m_State"]; b0 = st["rtBlend0"]
                print(f"    Pass {pi} ({pas['m_Name']}): cull={int(st['culling']['val'])} zw={int(st['zWrite']['val'])} zt={int(st['zTest']['val'])} blend=({int(b0['srcBlend']['val'])},{int(b0['destBlend']['val'])})")
                print(f"      VS CBs={[(nm[c['m_NameIndex']], c['m_Size']) for c in vsp['m_ConstantBuffers']]}")
                print(f"      PS texs={[(nm[t['m_NameIndex']], t['m_Index'], t['m_Dim']) for t in fsp['m_TextureParams']]} CBs={[(nm[c['m_NameIndex']], c['m_Size']) for c in fsp['m_ConstantBuffers']]}")
        elif cid == 72:
            v0 = obj["variants"][0]
            cbs = [(c["name"], c["byteSize"], [p["name"] for p in c["params"]]) for c in v0["constantBuffers"]]
            print(f"  [COMPUTE] {obj['m_Name']} (kernels={len(v0['kernels'])}) CBs={cbs}")
            for k in v0["kernels"]:
                assert k["code"][:4] == b"DXBC"
                texs = [(t["name"], t["bindPoint"], t["samplerBindPoint"], t["texDimension"]) for t in k["textures"]]
                uavs = [(u["name"], u["bindPoint"], u["texDimension"]) for u in k["outBuffers"]]
                print(f"    Kernel {k['name']:18s} tg={k['threadGroupSize']} dxbc={len(k['code'])}B tex={texs} uav={uavs}")
        elif cid == 142:
            print(f"  [ASSETBUNDLE] name={obj['m_AssetBundleName']} assets={[c['first'] for c in obj['m_Container']]}")
    print("[ALL CHECKS PASSED]")


if __name__ == "__main__":
    main()

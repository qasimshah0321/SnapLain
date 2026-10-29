"""Minimal reader for TechSmith .snag: 24-byte header + OLE/CFB container. Lists and dumps streams."""
import struct, sys, os

FREE, END = 0xFFFFFFFF, 0xFFFFFFFE

def read_cfb(b):
    assert b[:8] == bytes.fromhex("d0cf11e0a1b11ae1"), "not CFB"
    sec_shift, mini_shift = struct.unpack_from("<HH", b, 0x1E)
    ss, mss = 1 << sec_shift, 1 << mini_shift
    n_fat, dir_start, _, mini_cutoff, minifat_start, n_minifat, difat_start, n_difat = struct.unpack_from("<IIIIIIII", b, 0x2C)
    difat = [x for x in struct.unpack_from("<109I", b, 0x4C) if x != FREE]
    while difat_start not in (END, FREE) and n_difat:
        off = 512 + difat_start * ss if ss == 512 else ss * (difat_start + 1)
        ent = struct.unpack_from(f"<{ss // 4}I", b, off)
        difat += [x for x in ent[:-1] if x != FREE]
        difat_start, n_difat = ent[-1], n_difat - 1
    sec = lambda i: b[(i + 1) * ss:(i + 2) * ss]
    fat = []
    for s in difat[:n_fat]:
        fat += struct.unpack(f"<{ss // 4}I", sec(s))

    def chain(start, table):
        out, seen = [], set()
        while start not in (END, FREE) and start < len(table) and start not in seen:
            seen.add(start); out.append(start); start = table[start]
        return out

    read = lambda start: b"".join(sec(i) for i in chain(start, fat))
    dirdata = read(dir_start)
    entries = []
    for i in range(len(dirdata) // 128):
        e = dirdata[i * 128:(i + 1) * 128]
        nlen = struct.unpack_from("<H", e, 64)[0]
        name = e[:max(nlen - 2, 0)].decode("utf-16le", "replace")
        typ = e[66]
        left, right, child = struct.unpack_from("<III", e, 68)
        start, size = struct.unpack_from("<IQ", e, 116)
        entries.append(dict(i=i, name=name, type=typ, left=left, right=right, child=child, start=start, size=size & 0xFFFFFFFF))
    root = entries[0]
    ministream = read(root["start"])
    minifat = []
    if n_minifat:
        mf = read(minifat_start)
        minifat = list(struct.unpack(f"<{len(mf) // 4}I", mf))

    def data(e):
        if e["size"] < mini_cutoff:
            return b"".join(ministream[j * mss:(j + 1) * mss] for j in chain(e["start"], minifat))[:e["size"]]
        return read(e["start"])[:e["size"]]

    # walk tree for paths
    paths = {}
    def walk(idx, prefix):
        if idx == FREE or idx >= len(entries): return
        e = entries[idx]
        walk(e["left"], prefix)
        p = prefix + "/" + e["name"]
        paths[idx] = p
        if e["type"] in (1, 5): walk(e["child"], p)
        walk(e["right"], prefix)
    walk(root["child"], "")
    return entries, paths, data

if __name__ == "__main__":
    path, outdir = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else None)
    raw = open(path, "rb").read()
    print("header magic:", raw[:8], "guid:", raw[8:24].hex())
    entries, paths, data = read_cfb(raw[24:])
    for idx, p in sorted(paths.items(), key=lambda kv: kv[1]):
        e = entries[idx]
        kind = {1: "storage", 2: "stream"}.get(e["type"], e["type"])
        head = data(e)[:16] if e["type"] == 2 else b""
        print(f"{kind:8} {e['size']:>8}  {p}  {head!r}")
        if outdir and e["type"] == 2:
            fp = os.path.join(outdir, p.strip("/").replace("/", "__") or "root")
            open(fp, "wb").write(data(e))

#!/usr/bin/env python3
"""Build assets/luna.pak from the hand-drawn SVG set.

The client's skin is a single pack file, "LPAK": a magic, an entry count, then
per entry [u8 nameLen][name][u32 size][PNG bytes]. Entries are named
"<scheme>/<part>/<index>", e.g. "msn/framecaption/00".

This tool rasterises the redrawn SVGs at the exact size each slot expects and
writes a pack. It is deliberately separate from the client build so the pack can
be regenerated without the .NET toolchain.

Usage (on a machine with rsvg-convert):

    python build-luna-pack.py --assets <hearth-assets>/optimized-package \
                              --mapping mapping.json --out dist/luna.pak [--check]

--check repacks the current assets/luna.pak first and verifies the pack writer
produces byte-identical output, so a mapping bug cannot be mistaken for a
formatter bug.

The mapping file is {slot_name: {"svg": "svg/a26.svg", "size": [66, 29]}}.
Only slots present in the mapping are written; anything missing keeps whatever
the client's fallback drawing does, which is why the mapping is built part by
part rather than guessed.
"""
import argparse, json, os, shutil, struct, subprocess, sys, tempfile

MAGIC = b"LPAK"


def read_pack(path):
    d = open(path, "rb").read()
    if d[:4] != MAGIC:
        raise SystemExit("not a LPAK file: " + path)
    n = struct.unpack("<I", d[4:8])[0]
    i = 8
    out = []
    for _ in range(n):
        ln = d[i]; i += 1
        name = d[i:i + ln].decode("ascii"); i += ln
        sz = struct.unpack("<I", d[i:i + 4])[0]; i += 4
        out.append((name, d[i:i + sz])); i += sz
    if i != len(d):
        raise SystemExit("trailing bytes in %s: %d of %d consumed" % (path, i, len(d)))
    return out


def write_pack(path, entries):
    buf = bytearray()
    buf += MAGIC
    buf += struct.pack("<I", len(entries))
    for name, blob in entries:
        nb = name.encode("ascii")
        if len(nb) > 255:
            raise SystemExit("slot name too long: " + name)
        buf += bytes([len(nb)]) + nb + struct.pack("<I", len(blob)) + blob
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    with open(path, "wb") as f:
        f.write(buf)
    return len(buf)


def check_writer(reference):
    entries = read_pack(reference)
    tmp = os.path.join(tempfile.gettempdir(), "luna-check.pak")
    write_pack(tmp, entries)
    same = open(tmp, "rb").read() == open(reference, "rb").read()
    os.remove(tmp)
    print("pack writer round-trip: %s (%d entries)" % ("identical" if same else "DIFFERENT", len(entries)))
    return same


def render(svg, size, out_png):
    w, h = size
    exe = shutil.which("rsvg-convert")
    if not exe:
        raise SystemExit("rsvg-convert not found (install librsvg2-bin, or run this on the Linux box)")
    subprocess.run([exe, "-w", str(w), "-h", str(h), "-o", out_png, svg], check=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--assets", required=True, help="path to optimized-package (contains svg/)")
    ap.add_argument("--mapping", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--check", metavar="REFERENCE_PAK", help="verify the writer against an existing pack")
    ap.add_argument("--work", default=None, help="directory for rendered PNGs (kept for inspection)")
    args = ap.parse_args()

    if args.check and not check_writer(args.check):
        return 1

    mapping = json.load(open(args.mapping, encoding="utf-8"))
    work = args.work or tempfile.mkdtemp(prefix="luna-render-")
    os.makedirs(work, exist_ok=True)

    entries = []
    missing = []
    for slot in sorted(mapping):
        spec = mapping[slot]
        svg = os.path.join(args.assets, spec["svg"])
        if not os.path.exists(svg):
            missing.append((slot, spec["svg"]))
            continue
        png = os.path.join(work, slot.replace("/", "_") + ".png")
        render(svg, spec["size"], png)
        entries.append((slot, open(png, "rb").read()))

    size = write_pack(args.out, entries)
    print("wrote %s: %d slots, %d bytes" % (args.out, len(entries), size))
    if missing:
        print("missing SVGs (%d):" % len(missing))
        for slot, svg in missing[:20]:
            print("  %-28s %s" % (slot, svg))
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())

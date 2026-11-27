#!/usr/bin/env python3
"""Decode and encode Alientech slave files.

A `.slave` is a zip with two entries:

    tuned.bin   the firmware part the tool sends out - the image, or the part of it this job touches
    slave.xml   the job: from/to addresses, ECU (id, name, model id, mcu id) and the SHA-256 of the image

Nothing is encrypted and nothing is proprietary-compressed, so "decode" is unpacking and "encode" is packing with the
hash and timestamp kept consistent - which is what lets a file be edited here and sent back to the tool.

    python slave_file.py info  <file.slave>
    python slave_file.py decode <file.slave> --out dir
    python slave_file.py encode <dir> --out file.slave [--type tuned|original]
"""

import argparse
import hashlib
import json
import os
import re
import sys
import time
import zipfile


IMAGE_EXTENSIONS = (".bin", ".ori", ".mod", ".hex", ".s19")


def read_meta(xml):
    def fields(tag):
        return [m.group(1).strip() for m in re.finditer(rf"<{re.escape(tag)}(?:\s[^>]*)?>([^<]*)</{re.escape(tag)}>", xml)]

    def field(tag):
        found = fields(tag)
        return found[0] if found else ""

    # slave.xml has two <name> elements: the ECU's and the image file's ("tuned.bin")
    names = fields("name")
    ecu_name = next((n for n in names if not n.lower().endswith(IMAGE_EXTENSIONS)), "")
    data_name = next((n for n in names if n.lower().endswith(IMAGE_EXTENSIONS)), "")
    version = re.search(r'<slave\s[^>]*version="([^"]*)"', xml)

    return {
        "version": version.group(1) if version else "",
        "from": int(field("from") or 0),
        "to": int(field("to") or 0),
        "timestamp": field("timestamp"),
        "ecu_id": field("id"),
        "ecu_name": ecu_name,
        "model_id": field("model-id"),
        "mcu_id": field("mcu-id"),
        "data_name": data_name,
        "data_type": field("type"),
        "data_index": field("index"),
        "hash": field("hash"),
    }


def image_name(zip_file):
    """The image entry: a file (not a directory or macOS resource fork), preferring the usual image extensions."""
    files = [i.filename for i in zip_file.infolist()
             if not i.is_dir() and not i.filename.startswith("__MACOSX/") and not i.filename.lower().endswith(".xml")]
    if not files:
        raise ValueError("the slave file carries no image")
    return next((f for f in files if f.lower().endswith(IMAGE_EXTENSIONS)), files[0])


def command_info(path):
    with zipfile.ZipFile(path) as z:
        names = [i.filename for i in z.infolist()]
        xml = next((z.read(n).decode("utf-8", "replace") for n in names if n.lower().endswith(".xml")), "")
        meta = read_meta(xml)
        try:
            image = image_name(z)
        except ValueError:
            image = ""
        data = z.read(image) if image else b""
    print(f"{os.path.basename(path)}: zip with {len(names)} entr(y/ies): {', '.join(names)}")
    print(f"  image        {image}  {len(data):,} bytes")
    print(f"  sha256       {hashlib.sha256(data).hexdigest().upper()}")
    print(f"  hash in xml  {meta['hash']}  {'MATCHES' if meta['hash'].upper() == hashlib.sha256(data).hexdigest().upper() else 'DIFFERS'}")
    print(f"  ecu          {meta['ecu_name']} (id {meta['ecu_id']}, model {meta['model_id']})  type {meta['data_type']} #{meta['data_index']}")
    print(f"  address span 0x{meta['from']:08X} … 0x{meta['to']:08X}  ({meta['to'] - meta['from'] + 1:,} bytes declared)")
    print(f"  image covers {len(data):,} of those {meta['to'] - meta['from'] + 1:,} bytes")
    return 0


def command_decode(path, outdir):
    os.makedirs(outdir, exist_ok=True)
    with zipfile.ZipFile(path) as z:
        xml_name = next((i.filename for i in z.infolist() if i.filename.lower().endswith(".xml")), "")
        image = image_name(z)
        data = z.read(image)
        meta = read_meta(z.read(xml_name).decode("utf-8", "replace"))
    stem = os.path.splitext(os.path.basename(path))[0]
    bin_path = os.path.join(outdir, stem + ".bin")
    open(bin_path, "wb").write(data)
    open(os.path.join(outdir, stem + ".json"), "w", encoding="utf-8").write(json.dumps(meta, indent=2))
    print(f"image  -> {bin_path}  ({len(data):,} bytes)")
    print(f"meta   -> {os.path.join(outdir, stem + '.json')}")
    print(f"edit the .bin, then: python {os.path.basename(__file__)} encode \"{outdir}\" --out new.slave --template \"{path}\"")
    return 0


def command_encode(folder, out, template, data_type):
    bins = [f for f in os.listdir(folder) if f.lower().endswith((".bin", ".ori", ".mod"))]
    if len(bins) != 1:
        print(f"expected exactly one image in {folder}, found {len(bins)}: {bins}", file=sys.stderr)
        return 2
    image = os.path.join(folder, bins[0])
    data = open(image, "rb").read()
    digest = hashlib.sha256(data).hexdigest().upper()

    # the metadata comes from the original slave: only the hash, the timestamp and the type are ours to change
    with zipfile.ZipFile(template) as z:
        xml_name = next(i.filename for i in z.infolist() if i.filename.lower().endswith(".xml"))
        xml = z.read(xml_name).decode("utf-8")
        original = image_name(z)
        # keep each entry's compression method as the original had it: a re-packed file that differs in more than the
        # hash is a variable nobody needs when a tool refuses it
        methods = {i.filename: i.compress_type for i in z.infolist()}

    xml = re.sub(r"<hash>[^<]*</hash>", f"<hash>{digest}</hash>", xml)
    xml = re.sub(r"<timestamp>[^<]*</timestamp>", f"<timestamp>{int(time.time() * 1000)}</timestamp>", xml)
    xml = re.sub(r"<type>[^<]*</type>", f"<type>{data_type}</type>", xml)
    xml = re.sub(r"<name>[^<]*\.bin</name>", f"<name>{original}</name>", xml)

    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr(original, data, compress_type=methods.get(original, zipfile.ZIP_DEFLATED))
        z.writestr(xml_name, xml.encode("utf-8"), compress_type=methods.get(xml_name, zipfile.ZIP_DEFLATED))
    print(f"wrote {out}: {len(data):,} bytes of image, hash {digest[:16]}…, type {data_type}")
    print("the tool checks that hash: if it mismatches what it expects, it rejects the file")
    return 0


def main(argv=None):
    ap = argparse.ArgumentParser(description="Decode/encode Alientech slave files")
    sub = ap.add_subparsers(dest="command", required=True)
    info = sub.add_parser("info"); info.add_argument("file")
    dec = sub.add_parser("decode"); dec.add_argument("file"); dec.add_argument("--out", default=".")
    enc = sub.add_parser("encode"); enc.add_argument("folder"); enc.add_argument("--out", required=True)
    enc.add_argument("--template", required=True); enc.add_argument("--type", default="tuned")
    args = ap.parse_args(argv)
    if args.command == "info": return command_info(args.file)
    if args.command == "decode": return command_decode(args.file, args.out)
    return command_encode(args.folder, args.out, args.template, args.type)


if __name__ == "__main__":
    sys.exit(main())

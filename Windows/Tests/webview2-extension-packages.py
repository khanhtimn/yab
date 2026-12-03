"""Prepare disposable extension packages for the WebView2-only trial."""

import argparse
import base64
import hashlib
import io
import json
import stat
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path, PurePosixPath


STORE_KEY = "61f7f2a6bfcf74cd0bc1fe2497cc9b04254c658f79f2145392867ea8366367cf"
UBLOCK = "ddkjiahejlhfcafbddmgiahcphecmpfh"
BITWARDEN = "nngceckbapebfimnlniiiahkandclblb"
PREFIX = b"CRX3 SignedData\x00"
LOOPBACK = "http://127.0.0.1/*"


def varint(data, start):
    value = 0
    for shift in range(0, 64, 7):
        byte = data[start]
        start += 1
        value |= (byte & 127) << shift
        if byte < 128:
            return value, start
    raise ValueError("Invalid protobuf varint")


def fields(data):
    result = []
    cursor = 0
    while cursor < len(data):
        tag, cursor = varint(data, cursor)
        field, wire = divmod(tag, 8)
        if wire == 0:
            _, cursor = varint(data, cursor)
        elif wire == 2:
            size, cursor = varint(data, cursor)
            end = cursor + size
            if end > len(data):
                raise ValueError("Truncated protobuf field")
            result.append((field, data[cursor:end]))
            cursor = end
        else:
            raise ValueError(f"Unsupported protobuf field type {wire}")
    return result


def one(items, number):
    values = [value for field, value in items if field == number]
    if len(values) != 1:
        raise ValueError(f"Expected one protobuf field {number}")
    return values[0]


def extension_id(source):
    return source.hex().translate(str.maketrans("0123456789abcdef", "abcdefghijklmnop"))


def verify(openssl, package, expected, store):
    header_size = struct.unpack_from("<I", package, 8)[0]
    end = 12 + header_size
    if package[:8] != b"Cr24\x03\x00\x00\x00" or header_size > 1 << 20 or end >= len(package):
        raise ValueError("Expected a bounded CRX3 header")
    header = fields(package[12:end])
    signed_header = one(header, 10000)
    declared = one(fields(signed_header), 1)
    if len(declared) != 16 or extension_id(declared) != expected:
        raise ValueError(f"Unexpected signed extension ID, expected {expected}")
    archive = package[end:]
    developer = None
    publisher = False
    with tempfile.TemporaryDirectory() as scratch:
        scratch = Path(scratch)
        key_path = scratch / "proof.der"
        signature_path = scratch / "signature"
        signed_path = scratch / "signed"
        signed_path.write_bytes(PREFIX + struct.pack("<I", len(signed_header)) + signed_header + archive)
        for kind, proof in header:
            if kind not in (2, 3):
                continue
            public_key = one(fields(proof), 1)
            digest = hashlib.sha256(public_key).digest()
            key_path.write_bytes(public_key)
            signature_path.write_bytes(one(fields(proof), 2))
            subprocess.run(
                [openssl, "dgst", "-sha256", "-keyform", "DER", "-verify", key_path,
                 "-signature", signature_path, signed_path],
                check=True, capture_output=True,
            )
            if digest[:16] == declared:
                developer = public_key
            if digest.hex() == STORE_KEY:
                publisher = True
    if developer is None or (store and not publisher):
        raise ValueError(f"Required signature proof missing for {expected}")
    return archive, developer, publisher


def stage(openssl, package, expected, folder, store):
    archive, developer, publisher = verify(openssl, package, expected, store)
    with zipfile.ZipFile(io.BytesIO(archive)) as items:
        manifest = json.loads(items.read("manifest.json"))
        if manifest.get("manifest_version") != 3:
            raise ValueError("This trial accepts MV3 packages")
        # The installed folder is an immutable copy. Keep the original CRX as evidence.
        folder.mkdir()
        for entry in items.infolist():
            path = PurePosixPath(entry.filename)
            if (not path.parts or path.is_absolute() or ".." in path.parts
                    or "\\" in entry.filename or ":" in entry.filename
                    or any(part.endswith((".", " ")) or PurePosixPath(part).is_reserved() for part in path.parts)
                    or stat.S_ISLNK(entry.external_attr >> 16)):
                raise ValueError(f"Invalid fixture archive path {entry.filename}")
            if path.parts[0] == "_metadata" or path.as_posix() == "manifest.json":
                continue
            destination = folder.joinpath(*path.parts)
            if entry.is_dir():
                destination.mkdir(parents=True, exist_ok=True)
            else:
                destination.parent.mkdir(parents=True, exist_ok=True)
                with destination.open("xb") as output, items.open(entry) as source:
                    output.write(source.read())
        manifest["key"] = base64.b64encode(developer).decode("ascii")
        (folder / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
    return {
        "id": expected,
        "name": manifest["name"],
        "folder": str(folder),
        "version": manifest["version"],
        "permissions": sorted(set(manifest.get("permissions", [])) | set(manifest.get("host_permissions", []))),
        "popup": manifest.get("action", {}).get("default_popup"),
        "sha256": hashlib.sha256(package).hexdigest(),
        "storeProof": publisher,
    }


def encoded(number):
    if number < 128:
        return bytes([number])
    return bytes([(number & 127) + 128]) + encoded(number >> 7)


def field(number, value):
    return encoded(number * 8 + 2) + encoded(len(value)) + value


def fixture_package(openssl, scratch, key, public_key, version, resources):
    archive = io.BytesIO()
    manifest = {
        "name": "Yab Test Vault",
        "version": version,
        "manifest_version": 3,
        "incognito": "split",
        "action": {"default_popup": "popup.html"},
        "permissions": ["activeTab", "scripting", "storage", "tabs"],
        "host_permissions": [LOOPBACK] if version == "2.0" else [],
        "content_scripts": [{"matches": [LOOPBACK], "js": ["marker.js"]}] if version == "2.0" else [],
    }
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as output:
        output.writestr("manifest.json", json.dumps(manifest))
        output.writestr("popup.html", (resources / "test-vault.html").read_bytes())
        output.writestr("popup.js", (resources / "test-vault.js").read_bytes())
        output.writestr("marker.js", f"document.documentElement.dataset.yabTrialExtension = '{version}';")
    identity = hashlib.sha256(public_key).digest()[:16]
    signed_header = field(1, identity)
    signed_path = scratch / "fixture-message"
    signed_path.write_bytes(PREFIX + struct.pack("<I", len(signed_header)) + signed_header + archive.getvalue())
    signature = subprocess.check_output([openssl, "dgst", "-sha256", "-sign", key, signed_path])
    header = field(3, field(1, public_key) + field(2, signature)) + field(10000, signed_header)
    package = b"Cr24" + struct.pack("<II", 3, len(header)) + header + archive.getvalue()
    return package, extension_id(identity)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("openssl")
    parser.add_argument("old_ublock", type=Path)
    parser.add_argument("new_ublock", type=Path)
    parser.add_argument("bitwarden", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir()
    manifest = {}
    for name, source, expected in [
        ("storeOld", args.old_ublock, UBLOCK),
        ("storeNew", args.new_ublock, UBLOCK),
        ("bitwarden", args.bitwarden, BITWARDEN),
    ]:
        manifest[name] = stage(args.openssl, source.read_bytes(), expected, output / name, store=True)
    with tempfile.TemporaryDirectory() as temporary:
        scratch = Path(temporary)
        key = scratch / "fixture-key.pem"
        subprocess.run(
            [args.openssl, "genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", key],
            check=True, capture_output=True,
        )
        public_key = subprocess.check_output([args.openssl, "pkey", "-in", key, "-pubout", "-outform", "DER"])
        for name, version in [("fixtureOld", "1.0"), ("fixtureNew", "2.0")]:
            package, identity = fixture_package(args.openssl, scratch, key, public_key, version, Path(__file__).parent)
            (output / f"{name}.crx").write_bytes(package)
            manifest[name] = stage(args.openssl, package, identity, output / name, store=False)
    (output / "packages.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    for name, entry in manifest.items():
        print(f"{name}: {entry['id']} {entry['version']}, Store publisher proof={entry['storeProof']}")
    print("Store update added permissions:", sorted(set(manifest["storeNew"]["permissions"]) - set(manifest["storeOld"]["permissions"])))


if __name__ == "__main__":
    main()

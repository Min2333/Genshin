"""Restore only pinned SDK files. Network access is opt-in."""
from __future__ import annotations

import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import tarfile
import urllib.request
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CACHE = ROOT / "artifacts"
LOCK = json.loads((HERE / "deps.lock.json").read_text(encoding="utf8"))
WV, LK = LOCK["webview"], LOCK["livekit"]
TARGET = HERE / "app" / "livekit-client.umd.min.js"
SDK_FILE = "dist/livekit-client.umd.js"


def verify(data, expected, name):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError("SHA-256 mismatch: " + name)
    return data


def download_if_missing(path, package, online):
    if path.is_file():
        return path.read_bytes()
    if not online:
        raise ValueError(f"Missing {path.name}. Supply a local archive or use --download.")
    print("Downloading", package["name"], package["version"])
    with urllib.request.urlopen(package["url"], timeout=90) as response:
        if not response.url.startswith("https://"):
            raise ValueError("Insecure package redirect")
        return response.read()


def save(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    if not path.exists() or path.read_bytes() != data:
        path.write_bytes(data)


def restore_webview(path, online):
    raw = download_if_missing(path, WV, online)
    verify(raw, WV["sha256"], WV["name"])
    # Read by an explicit allow-list. Never expand archive paths directly.
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        files = {n: verify(archive.read(n), h, n) for n, h in WV["files"].items()}
    for name, data in files.items():
        save(HERE / "webview" / name, data)
    if not path.exists():
        save(path, raw)


def restore_livekit(path, online):
    if path.is_dir():
        meta = json.loads((path / "package.json").read_text(encoding="utf-8-sig"))
        if meta["name"] != LK["name"] or meta["version"] != LK["version"]:
            raise ValueError("Incorrect LiveKit package")
        files = {n: verify((path / n).read_bytes(), h, n) for n, h in LK["files"].items()}
    else:
        raw = download_if_missing(path, LK, online)
        if "sha512-" + base64.b64encode(hashlib.sha512(raw).digest()).decode() != LK["integrity"]:
            raise ValueError("LiveKit npm archive does not match package integrity")
        with tarfile.open(fileobj=io.BytesIO(raw), mode="r:gz") as archive:
            files = {}
            for name, expected in LK["files"].items():
                member = archive.getmember("package/" + name)
                if not member.isfile():
                    raise ValueError("Invalid npm archive member")
                files[name] = verify(archive.extractfile(member).read(), expected, name)
        if not path.exists():
            save(path, raw)
    save(TARGET, files[SDK_FILE])


def check():
    for name, expected in WV["files"].items():
        verify((HERE / "webview" / name).read_bytes(), expected, name)
    verify(TARGET.read_bytes(), LK["files"][SDK_FILE], SDK_FILE)
    for path, expected in [
        ("LiveKit-Client-LICENSE.txt", LK["files"]["LICENSE"]),
        ("WebView2-LICENSE.txt", WV["files"]["LICENSE.txt"]),
        ("WebView2-NOTICE.txt", WV["files"]["NOTICE.txt"]),
    ]:
        verify((ROOT / "licenses" / path).read_bytes(), expected, path)
    print("PASS WebView2", WV["version"], "and LiveKit", LK["version"], "checksums")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--webview", type=Path, default=CACHE / WV["url"].split("/")[-1])
    parser.add_argument("--livekit", type=Path, default=CACHE / LK["url"].split("/")[-1])
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--download", action="store_true", help="download missing pinned archives")
    group.add_argument("--check", action="store_true", help="verify existing SDK files only")
    opts = parser.parse_args()
    try:
        if not opts.check:
            restore_webview(opts.webview, opts.download)
            restore_livekit(opts.livekit, opts.download)
        check()
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, tarfile.TarError) as error:
        raise SystemExit(str(error))

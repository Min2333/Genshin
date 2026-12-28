"""Render the deployment template in private/ without logging configuration."""
from __future__ import annotations

import hashlib
import ipaddress
from pathlib import Path
import re

HERE = Path(__file__).resolve().parent
PRIVATE = HERE.parent / "private"


def render(template: str, config: str, key: bytes) -> str:
    host = re.findall(r'\bHost\s*=\s*"([0-9.]+)"\s*;', config)
    if len(host) != 1:
        raise ValueError("Expected one Host.")
    ip = ipaddress.IPv4Address(host[0])
    if not ip.is_global or ip.is_multicast:
        raise ValueError("Expected a public IPv4 address.")
    if len(key) != 32 or len(set(key)) == 1:
        raise ValueError("Expected a random 32-byte team key.")
    proof = hashlib.sha256(b"tongping-sfu-v1:" + key).hexdigest().encode("ascii")
    digest = hashlib.sha256(proof).hexdigest()
    if template.count("__PUBLIC_IP__") != 1 or template.count("__PROOF_HASH__") != 1:
        raise ValueError("Invalid deployment template.")
    return template.replace("__PUBLIC_IP__", str(ip)).replace("__PROOF_HASH__", digest)


if __name__ == "__main__":
    try:
        script = render((HERE / "install.sh").read_text(encoding="utf8"),
                        (PRIVATE / "SfuEndpoint.cs").read_text(encoding="utf-8-sig"),
                        (PRIVATE / "team.bin").read_bytes())
        destination = PRIVATE / "install.sh"
        # Refuse to overwrite a previous private file, including a symlink.
        destination.touch(mode=0o600, exist_ok=False)
        destination.write_text(script, encoding="utf8", newline="\n")
    except FileExistsError:
        raise SystemExit("private/install.sh exists. Move the old file to secure storage first.")
    except (ValueError, OSError):
        raise SystemExit("Check the deployment template and private files. See server/README.md.")
    print("Prepared private/install.sh locally. Keep this file private.")

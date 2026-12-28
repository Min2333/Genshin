"""Reject placeholder or malformed release configuration without printing its value."""
import ipaddress
from pathlib import Path
import re

root = Path(__file__).resolve().parent.parent / "private"
try:
    config = (root / "SfuEndpoint.cs").read_text(encoding="utf-8-sig")
    team = (root / "team.bin").read_bytes()
except OSError:
    raise SystemExit("Missing private configuration. Read the release section of README.md.")
host = re.findall(r'\bHost\s*=\s*"([0-9.]+)"\s*;', config)
pin = re.findall(r'\bPin\s*=\s*"([A-Fa-f0-9]{64})"\s*;', config)
try:
    address = ipaddress.IPv4Address(host[0]) if len(host) == 1 else None
except ValueError:
    address = None
if not address or not address.is_global or address.is_multicast:
    raise SystemExit("Expected a public IPv4 address for the release server.")
if len(pin) != 1 or len(set(pin[0])) == 1:
    raise SystemExit("Missing or placeholder TLS fingerprint.")
if len(team) != 32 or len(set(team)) == 1:
    raise SystemExit("Expected a private 32-byte team key.")

"""
Skapar den inbyggda tillverkarlistan src/NetInfo/Assets/oui.txt.gz (körs av GitHub Actions före bygget).
Källa: IEEE:s officiella OUI-register, med Wiresharks lista som reserv. Misslyckas båda byggs
programmet ändå – då slås tillverkare upp online i stället.

  python tools/make_oui.py
"""
import csv
import gzip
import io
import os
import re
import sys
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "src", "NetInfo", "Assets", "oui.txt.gz")
UA = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) NetInfo-build"}

SUFFIX = re.compile(
    r"[\s,]+(co\.?,?\s*ltd\.?|company\s+limited|co\.?|ltd\.?|limited|inc\.?|incorporated|corp\.?|corporation|"
    r"gmbh|ag|s\.?a\.?|s\.?p\.?a\.?|b\.?v\.?|llc|l\.?l\.?c\.?|oy|ab|a/s|as|pte\.?|pty\.?|plc|srl|kg|kk|sas)\.?$",
    re.IGNORECASE,
)


def tidy(name: str) -> str:
    name = " ".join(name.replace("\t", " ").split())
    for _ in range(3):
        new = SUFFIX.sub("", name).strip(" ,.")
        if new == name or not new:
            break
        name = new
    return name


def fetch(url: str) -> str:
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=60) as r:
        return r.read().decode("utf-8", errors="replace")


def from_ieee() -> dict:
    text = fetch("https://standards-oui.ieee.org/oui/oui.csv")
    out = {}
    for row in csv.DictReader(io.StringIO(text)):
        key = (row.get("Assignment") or "").strip().upper()
        org = (row.get("Organization Name") or "").strip()
        if len(key) == 6 and org:
            out[key] = tidy(org)
    return out


def from_wireshark() -> dict:
    text = fetch("https://www.wireshark.org/download/automated/data/manuf")
    out = {}
    for line in text.splitlines():
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) < 2 or "/" in parts[0]:
            continue
        key = parts[0].replace(":", "").replace("-", "").upper()
        name = parts[2] if len(parts) > 2 and parts[2].strip() else parts[1]
        if len(key) == 6:
            out[key] = tidy(name)
    return out


def main():
    table = {}
    for source in (from_ieee, from_wireshark):
        try:
            table = source()
            if len(table) > 10000:
                print(f"{source.__name__}: {len(table)} tillverkare")
                break
        except Exception as e:  # noqa: BLE001
            print(f"{source.__name__} misslyckades: {e}")
    if len(table) < 10000:
        print("Ingen tillverkarlista kunde hämtas – programmet slår upp tillverkare online i stället.")
        return 0
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    data = "".join(f"{k}\t{v}\n" for k, v in sorted(table.items())).encode("utf-8")
    with gzip.open(OUT, "wb", compresslevel=9) as f:
        f.write(data)
    print(f"Skrev {OUT} ({os.path.getsize(OUT) // 1024} kB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())

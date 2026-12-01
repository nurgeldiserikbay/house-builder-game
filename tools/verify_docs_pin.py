"""REPO-T01 (partial): mirrored fixtures are byte-identical to the pinned docs SHA.

Usage: python tools/verify_docs_pin.py <path-to-house-builder-docs-checkout>
"""
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def main() -> int:
    docs = Path(sys.argv[1]).resolve()
    pin = json.loads((ROOT / "docs-pin.json").read_text(encoding="utf-8"))
    sha = pin["sha"]
    subprocess.run(["git", "-C", str(docs), "cat-file", "-e", f"{sha}^{{commit}}"], check=True)
    bad = []
    for rel in pin["mirroredFiles"]:
        expected = subprocess.run(["git", "-C", str(docs), "show", f"{sha}:{rel}"], check=True, capture_output=True).stdout
        local = ROOT / pin["mirrorRoot"] / Path(rel).relative_to("fixtures")
        if not local.exists() or local.read_bytes() != expected:
            bad.append(rel)
    if bad:
        print("Mirror differs from pinned docs SHA:", ", ".join(bad))
        return 1
    print(f"{len(pin['mirroredFiles'])} mirrored fixtures match docs {sha}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

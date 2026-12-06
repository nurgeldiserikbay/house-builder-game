"""Independent Python reference for deterministic entity IDs (candidate profile hb-entity-id-1, WM-09/OD-05).

ID = uuid5(NS, f"{commandId}/{allocationKey}"), NS = uuid5(NAMESPACE_URL, "urn:house-builder:entity-id:1").
Writes Fixtures/game/entity-ids.v1.json; the C# DeterministicIds must reproduce every vector.
"""
import json
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
NS = uuid.uuid5(uuid.NAMESPACE_URL, "urn:house-builder:entity-id:1")

CASES = [
    ("00000000-0000-4000-8000-000000000001", "wall/0"),
    ("00000000-0000-4000-8000-000000000001", "wall/0/start"),
    ("00000000-0000-4000-8000-000000000001", "wall/0/end"),
    ("00000000-0000-4000-8000-000000000001", "wall/1"),
    ("ffffffff-ffff-4fff-bfff-ffffffffffff", "wall/0"),
    ("3f1c2a9e-7b44-4c1d-9e0f-5a6b7c8d9e0f", "split/7f/tail"),
    ("3f1c2a9e-7b44-4c1d-9e0f-5a6b7c8d9e0f", "комната/1"),
    ("3f1c2a9e-7b44-4c1d-9e0f-5a6b7c8d9e0f", "emoji/\U0001F3E0"),
    ("3f1c2a9e-7b44-4c1d-9e0f-5a6b7c8d9e0f", "k" * 256),
]


def main() -> None:
    vectors = [{"commandId": c, "allocationKey": k, "entityId": str(uuid.uuid5(NS, f"{c}/{k}"))} for c, k in CASES]
    doc = {
        "profile": "hb-entity-id-1",
        "namespace": str(NS),
        "rule": "uuid5(namespace, utf8(commandId + '/' + allocationKey))",
        "vectors": vectors,
    }
    out = ROOT / "Fixtures" / "game" / "entity-ids.v1.json"
    out.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()

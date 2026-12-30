"""Print Basic declaration inputs, not expected behavior. Run with the verified corpus directory."""
import hashlib
import json
from pathlib import Path
import sys

# Reviewed at a2ui-project/a2ui 1ff5fdafe. A new pin needs a fresh comparison review.
catalog = json.loads((Path(sys.argv[1]) / "catalogs/basic/v1/catalog.json").read_bytes())
reviewed = "64c7fff7e2c2d45ffe34a34a5a5093b3771caadec76735173a179fa52a2e13b3"
changed = hashlib.sha256(json.dumps(catalog, sort_keys=True).encode()).hexdigest() != reviewed


def inventory(schema, path):
    if not isinstance(schema, dict):
        return
    facts = {k: schema[k] for k in ("enum", "default", "required", "$ref") if k in schema}
    if "properties" in schema:
        facts["properties"] = list(schema["properties"])
    if facts:
        print(json.dumps({"path": path, **facts}, ensure_ascii=False))
    for name, field in schema.get("properties", {}).items():
        inventory(field, [*path, "properties", name])
    for keyword in ("items", "additionalProperties", "if", "then", "else"):
        inventory(schema.get(keyword), [*path, keyword])
    for keyword in ("anyOf", "oneOf", "allOf", "prefixItems"):
        for i, branch in enumerate(schema.get(keyword, [])):
            inventory(branch, [*path, keyword, i])


for group in ("components", "functions", "$defs"):
    for entry, definition in catalog[group].items():
        inventory(definition, [group, entry])
if changed:
    sys.exit("Unclassified Basic catalog change. Compare these rows with the previous pin before updating expectations.")

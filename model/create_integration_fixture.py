"""Synthetic fixtures stay in artifacts/npu, NEVER the user's learning directory."""
import json
from pathlib import Path
from model_tools import calibrate, export_ir, atomic_json
from test_model import synthetic_rows

root=Path(__file__).resolve().parents[1]/"artifacts/npu/integration-fixture"
generation=root/"models/generation-synthetic-test-only"
generation.mkdir(parents=True,exist_ok=True)
model=calibrate(synthetic_rows())
assert model["Accepted"]
atomic_json(generation/"model.json",model)
export_ir(model,generation/"model.xml")
atomic_json(root/"models/active.json",{"Directory":generation.name})
print("Synthetic test generation ready; no production learning data touched.")

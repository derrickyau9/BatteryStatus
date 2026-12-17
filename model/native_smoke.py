"""Checks the shipping native worker, without installing synthetic weights as a model."""
import json
from pathlib import Path
import subprocess
import time
import statistics

root = Path(__file__).resolve().parents[1]
fixture = root / "artifacts/npu/fixture.xml"
process = subprocess.Popen([str(root / "bin/DerrickBatteryDesk.exe"), "--model-worker", str(fixture)],
                           stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                           text=True, creationflags=subprocess.CREATE_NO_WINDOW)
try:
    ready = process.stdout.readline().strip()
    if ready != "READY NPU":
        raise RuntimeError(ready or process.stderr.read())
    results = []
    for _ in range(20):
        process.stdin.write(json.dumps([.2,.1,.2,.4,.18,.17,.01,1]) + "\n"); process.stdin.flush()
        results.append(json.loads(process.stdout.readline()))
    assert all(r["Device"] == "NPU" and abs(r["Watts"]-14) < .15 for r in results)
    report = {"SyntheticFixtureOnly": True, "NativeWorker": True, "Device": "NPU", "Requests": len(results),
              "MedianInferenceMs": statistics.median(r["Milliseconds"] for r in results[1:]),
              "MaxError": max(abs(r["Watts"]-14) for r in results), "EnergyBenefitMeasured": False}
    process.stdin.close(); process.wait(timeout=5)
    report["ExitsOnParentPipeClose"] = process.returncode == 0
    print(json.dumps(report))
    (root / "artifacts/npu/native-smoke.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
finally:
    if process.poll() is None: process.kill()

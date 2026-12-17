"""Local calibration + explicitly synthetic NPU transport test. No network calls."""
import argparse
import json
import os
from pathlib import Path
import time

os.environ.setdefault("OPENVINO_TELEMETRY_CONSENT", "0")
os.environ["OPENBLAS_NUM_THREADS"] = "1"
os.environ["OMP_NUM_THREADS"] = "1"
import numpy as np

SCHEMA = 1
FEATURES = 8
MIN_SAMPLES = 90


def network(seed=1701):
    rng = np.random.default_rng(seed)
    return rng.normal(0, .65, (FEATURES, 32)), rng.normal(0, .3, (32,))


def design(x, w, b):
    return np.concatenate([np.maximum(0, x @ w + b), x, np.ones((len(x), 1))], axis=1)


def predict(model, x):
    return design(np.asarray(x), np.asarray(model["HiddenWeights"]), np.asarray(model["HiddenBias"])) @ np.asarray(model["OutputWeights"])


def calibrate(rows):
    if len(rows) < MIN_SAMPLES:
        return {"Accepted": False, "Samples": len(rows), "Reason": "need_90_samples"}
    # Rows are chronological pairs: features at t, energy target over (t,t+120s].
    x = np.asarray([r["Features"] for r in rows], dtype=np.float64)
    y = np.asarray([r["TargetWatts"] for r in rows], dtype=np.float64)
    if x.shape != (len(rows), FEATURES) or not np.isfinite(x).all() or not np.isfinite(y).all():
        raise ValueError("invalid sample shape or nonfinite values")
    if np.any(x < 0) or np.any(x > 1) or np.any(y <= .1) or np.any(y > 300):
        raise ValueError("samples outside physical bounds")
    split = int(len(rows) * .75)
    train_end = split - 2  # temporal purge; no randomized overlapping-window split
    w, b = network()
    mean = x[:train_end].mean(axis=0)
    std = x[:train_end].std(axis=0)
    scale = np.where(std < 1e-4, 1.0, np.maximum(std, .02))
    # Learn scaling from the training prefix only. Low CPU fractions must not
    # disappear under ridge regularization. Fold normalization into exported
    # weights so the native CPU/NPU paths still accept the original features.
    a = design((x-mean)/scale, w, b)
    reg = np.eye(a.shape[1]) * 1.0
    reg[-1, -1] = 1e-6
    weights = np.linalg.solve(a[:train_end].T @ a[:train_end] + reg, a[:train_end].T @ y[:train_end])
    predicted = a[split:] @ weights
    error = np.abs(predicted - y[split:])
    mae = float(error.mean())
    baseline = float(np.abs(x[split:, 4] * 300 - y[split:]).mean())
    accepted = mae <= max(3.0, float(y[split:].mean()) * .25) and mae < baseline * .95
    raw_w = w / scale[:, None]
    raw_b = b - mean @ raw_w
    raw_out = weights.copy()
    raw_out[32:40] /= scale
    raw_out[-1] -= mean @ raw_out[32:40]
    # Export precisely the evaluated model. The held-out tail is never refitted.
    return {
        "Schema": SCHEMA, "Accepted": accepted, "Samples": len(rows),
        "DataLastUtc": rows[-1].get("EndUtc", ""),
        "Reason": "validated" if accepted else "no_validated_gain", "TrainSamples": train_end,
        "ValidationSamples": len(rows)-split, "MaeWatts": mae, "BaselineMaeWatts": baseline,
        "ResidualP90Watts": float(np.quantile(error, .9)),
        "HiddenWeights": raw_w.tolist(), "HiddenBias": raw_b.tolist(), "OutputWeights": raw_out.tolist(),
        "MinFeatures": x[:train_end].min(axis=0).tolist(), "MaxFeatures": x[:train_end].max(axis=0).tolist(),
        "CreatedUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
    }


def export_ir(model, destination):
    import openvino as ov
    from openvino import opset13 as op
    x = op.parameter([1, FEATURES], np.float32, name="observations")
    w = np.asarray(model["HiddenWeights"], np.float32)
    b = np.asarray(model["HiddenBias"], np.float32)
    out = np.asarray(model["OutputWeights"], np.float32)
    h = op.relu(op.add(op.matmul(x, op.constant(w), False, False), op.constant(b)))
    joined = op.concat([h, x], 1)
    y = op.add(op.matmul(joined, op.constant(out[:-1, None]), False, False), op.constant(out[-1:].reshape(1, 1)))
    ov.save_model(ov.Model([y], [x], "DerrickYao.PowerForecast"), str(destination), compress_to_fp16=False)


def atomic_json(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(data, ensure_ascii=False, allow_nan=False), encoding="utf-8")
    os.replace(temp, path)


def smoke(folder):
    import openvino as ov
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    w, b = network()
    out = np.zeros(41); out[32] = 30; out[-1] = 8
    fixture = {"HiddenWeights": w.tolist(), "HiddenBias": b.tolist(), "OutputWeights": out.tolist()}
    export_ir(fixture, folder / "fixture.xml")
    atomic_json(folder / "fixture.json", fixture)
    core = ov.Core()
    start = time.perf_counter()
    compiled = core.compile_model(str(folder / "fixture.xml"), "NPU", {"PERFORMANCE_HINT": "LATENCY", "NPU_TURBO": "NO"})
    load_ms = (time.perf_counter() - start) * 1000
    request = compiled.create_infer_request()
    x = np.asarray([[.2, .1, .2, .4, .18, .17, .01, 1]], np.float32)
    values, latency = [], []
    for _ in range(30):
        start = time.perf_counter(); request.infer({0: x}); latency.append((time.perf_counter()-start)*1000)
        values.append(float(request.get_output_tensor().data.flat[0]))
    expected = float(predict(fixture, x)[0])
    error = max(abs(v-expected) for v in values)
    result = {"SyntheticFixtureOnly": True, "Version": ov.__version__, "Device": core.get_property("NPU", "FULL_DEVICE_NAME"),
              "ExecutionDevices": compiled.get_property("EXECUTION_DEVICES"), "LoadMs": load_ms,
              "MedianInferenceMs": float(np.median(latency[1:])), "Expected": expected,
              "Actual": values[-1], "MaxAbsoluteError": error, "EnergyBenefitMeasured": False}
    atomic_json(folder / "npu-smoke.json", result)
    if error > .15: raise RuntimeError("NPU numerical parity failed")
    print(json.dumps(result, ensure_ascii=False))


def train(data, output):
    rows = [json.loads(line) for line in Path(data).read_text(encoding="utf-8-sig").splitlines() if line.strip()]
    if len(rows) > 2048: rows = rows[-2048:]
    result = calibrate(rows)
    folder = Path(output); folder.mkdir(parents=True, exist_ok=True)
    atomic_json(folder / "calibration.json", result)
    if result["Accepted"]:
        # A generation directory plus atomic pointer prevents mixed JSON/IR weights.
        generation = folder / ("generation-" + str(time.time_ns()))
        generation.mkdir()
        atomic_json(generation / "model.json", result)
        export_ir(result, generation / "model.xml")
        atomic_json(folder / "active.json", {"Directory": generation.name})
    print(json.dumps({k:v for k,v in result.items() if not isinstance(v, list)}, ensure_ascii=False))


if __name__ == "__main__":
    p = argparse.ArgumentParser(); sub = p.add_subparsers(dest="command", required=True)
    s = sub.add_parser("smoke"); s.add_argument("folder")
    t = sub.add_parser("train"); t.add_argument("data"); t.add_argument("output")
    args = p.parse_args()
    if args.command == "smoke": smoke(args.folder)
    else: train(args.data, args.output)

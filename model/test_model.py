import copy
import datetime
import json
from pathlib import Path
import tempfile
import unittest
import numpy as np
from model_tools import calibrate, predict, train, export_ir

def synthetic_rows(n=160):
    rng=np.random.default_rng(72)
    x=rng.uniform(.05,.9,(n,8))
    x[:,4:6]=rng.uniform(.03,.18,(n,2)); x[:,7]=1
    y=8+30*x[:,0]+8*x[:,2]+5*x[:,3]
    start=datetime.datetime(2026,1,1,tzinfo=datetime.timezone.utc)
    return [{"Features":a.tolist(),"TargetWatts":float(b),"EndUtc":(start+datetime.timedelta(seconds=i*120)).isoformat()}
            for i,(a,b) in enumerate(zip(x,y))]

class CalibrationTests(unittest.TestCase):
    def test_no_fabricated_prediction_when_cold(self):
        self.assertFalse(calibrate([])["Accepted"])
        self.assertFalse(calibrate(synthetic_rows(89))["Accepted"])

    def test_learns_synthetic_relationship_and_reports_holdout(self):
        m=calibrate(synthetic_rows())
        self.assertTrue(m["Accepted"])
        self.assertLess(m["MaeWatts"],3)
        self.assertEqual(m["TrainSamples"],118)
        self.assertEqual(m["ValidationSamples"],40)

    def test_perfect_persistence_baseline_rejects_needless_model(self):
        rows=synthetic_rows()
        for r in rows: r["TargetWatts"]=r["Features"][4]*300
        self.assertFalse(calibrate(rows)["Accepted"])

    def test_validation_targets_do_not_leak_into_weights(self):
        rows=synthetic_rows(); first=calibrate(rows)
        altered=copy.deepcopy(rows)
        for r in altered[120:]: r["TargetWatts"]+=50
        second=calibrate(altered)
        self.assertEqual(first["OutputWeights"],second["OutputWeights"])
        self.assertFalse(second["Accepted"])

    def test_invalid_values_fail_closed(self):
        for value in [float("nan"), float("inf"), -10, 2]:
            rows=synthetic_rows(); rows[0]["Features"][0]=value
            with self.assertRaises(ValueError): calibrate(rows)

    def test_rejected_model_is_not_published(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp); data=folder/"samples.jsonl"
            data.write_text("\n".join(json.dumps(r) for r in synthetic_rows(89)))
            train(data,folder/"models")
            self.assertFalse((folder/"models/active.json").exists())

    def test_generation_is_consistent_and_openvino_matches_numpy(self):
        import openvino as ov
        rows=synthetic_rows()
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp); data=folder/"samples.jsonl"
            data.write_text("\n".join(json.dumps(r) for r in rows))
            train(data,folder/"models")
            pointer=json.loads((folder/"models/active.json").read_text())
            generation=folder/"models"/pointer["Directory"]
            metadata=json.loads((generation/"model.json").read_text())
            compiled=ov.Core().compile_model(generation/"model.xml","CPU",{"INFERENCE_NUM_THREADS":1})
            x=np.asarray(rows[4]["Features"],np.float32).reshape(1,8)
            actual=float(compiled(x)[0].flat[0]); expected=float(predict(metadata,x)[0])
            self.assertAlmostEqual(actual,expected,places=2)

if __name__=="__main__": unittest.main(verbosity=2)

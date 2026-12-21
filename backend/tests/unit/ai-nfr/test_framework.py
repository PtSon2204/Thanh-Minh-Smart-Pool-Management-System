"""Synthetic fixtures validate the evaluator, not AI model quality."""
import unittest
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'system/ai-nfr'))
from metrics import confusion,evaluate_episodes,summary
class MetricContracts(unittest.TestCase):
 def test_zero_denominators_are_unavailable(self):
  m=confusion(0,0,0,0);self.assertIsNone(m['accuracy']);self.assertIsNone(m['recall']);self.assertIsNone(m['precision'])
 def test_known_confusion_counts(self):
  m=confusion(8,9,1,2);self.assertAlmostEqual(m['accuracy'],.85);self.assertAlmostEqual(m['recall'],.8);self.assertAlmostEqual(m['f1'],16/19)
 def test_repeated_frame_updates_are_not_independent_events(self):
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=[dict(datasetId='synthetic',personId='person',label='DROWNING',startSeconds=1,endSeconds=5)])
  p=dict(datasetId='synthetic',personId='person',cameraId='camera',trackId='track',episodeId='episode',onsetSeconds=2)
  m=evaluate_episodes(manifest,[p,p,p]);self.assertEqual(m['TP'],1);self.assertEqual(m['duplicateEpisodes'],0)
 def test_separate_episode_on_same_danger_is_duplicate(self):
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=[dict(datasetId='synthetic',personId='person',label='DROWNING',startSeconds=1,endSeconds=5)])
  p=dict(datasetId='synthetic',personId='person',cameraId='camera',trackId='track',episodeId='a',onsetSeconds=2)
  m=evaluate_episodes(manifest,[p,dict(p,episodeId='b')]);self.assertEqual(m['TP'],1);self.assertEqual(m['duplicateEpisodes'],1)
 def test_unknown_identity_is_not_a_true_positive(self):
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=[dict(datasetId='synthetic',personId='person',label='DROWNING',startSeconds=1,endSeconds=5)])
  m=evaluate_episodes(manifest,[dict(datasetId='synthetic',personId='other',cameraId='camera',trackId='track',episodeId='a',onsetSeconds=2)]);self.assertEqual(m['FN'],1);self.assertEqual(m['unscoredPredictedEpisodes'],1)
 def test_injected_predictions_are_rejected(self):
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=[dict(datasetId='synthetic',personId='person',label='NORMAL',startSeconds=1,endSeconds=5)])
  with self.assertRaises(ValueError):evaluate_episodes(manifest,[dict(injected=True)])
 def test_unreviewed_manifest_is_rejected(self):
  with self.assertRaises(ValueError):evaluate_episodes({},[])
 def test_percentiles_and_nonfinite_values(self):
  m=summary([1,2,3,4,None,float('nan')]);self.assertEqual(m['n'],4);self.assertEqual(m['median'],2.5);self.assertAlmostEqual(m['p95'],3.85)
 def test_normal_camera_hours_are_not_summed_person_time(self):
  episodes=[dict(datasetId='synthetic',cameraId='camera',personId=p,label='NORMAL',startSeconds=0,endSeconds=3600) for p in ['one','two']]
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=episodes,normalCameraExposure=[dict(datasetId='synthetic',cameraId='camera',startSeconds=0,endSeconds=3600)])
  predictions=[dict(datasetId='synthetic',cameraId='camera',personId='one',trackId='track',episodeId='a',onsetSeconds=10),dict(datasetId='synthetic',cameraId='camera',personId='one',trackId='track',episodeId='b',onsetSeconds=20)]
  m=evaluate_episodes(manifest,predictions);self.assertEqual(m['normalCameraHours'],1);self.assertEqual(m['falseAlarmsPerCameraHour'],2);self.assertEqual(m['FP'],1)
 def test_overlapping_person_annotations_are_rejected(self):
  manifest=dict(annotationApproved=True,identityMappingReviewed=True,episodes=[dict(datasetId='synthetic',personId='person',label='DROWNING',startSeconds=0,endSeconds=5),dict(datasetId='synthetic',personId='person',label='DROWNING',startSeconds=4,endSeconds=8)])
  with self.assertRaises(ValueError):evaluate_episodes(manifest,[])
 def test_cpu_counter_rates_are_normalized_by_host_cores(self):
  import json,tempfile
  from pathlib import Path
  from report import cpu_window
  with tempfile.TemporaryDirectory(prefix='smartpool-nfr-metric-') as tmp:
   p=Path(tmp);(p/'pipeline.json').write_text(json.dumps(dict(startedUtc='2026-01-01T00:00:00+00:00',loads=[dict(requestedCameras=1,startedMonotonicSeconds=0,endedMonotonicSeconds=3)])))
   samples=[dict(monotonicSeconds=t,utc='2026-01-01T00:00:0'+str(t)+'+00:00',processes=[dict(pid=1,cpuSeconds=cpu)]) for t,cpu in [(0,1),(2,3)]]
   (p/'resource-samples.json').write_text(json.dumps(samples));self.assertEqual(cpu_window(p,1,4)['meanOwnedCpuHostPercent'],25)
if __name__=='__main__':unittest.main()

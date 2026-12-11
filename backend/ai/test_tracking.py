"""Regression tests for ByteTrack identity continuity; no model inference or alert writes."""
import unittest
import json
from pathlib import Path
from types import SimpleNamespace

import numpy as np
from ultralytics.engine.results import Boxes
from worker import CameraTracker


def tracker():
    return CameraTracker(SimpleNamespace(track_high_thresh=.25, track_low_thresh=.1,
        new_track_thresh=.25, track_buffer=30, match_thresh=.8, fuse_score=True))


def observe(tracking, rows, observed_at=None):
    return tracking.update(Boxes(np.asarray(rows, dtype=np.float32).reshape(-1, 6), (120, 160)).numpy(), observed_at=observed_at)


class TrackingContinuityTests(unittest.TestCase):
    def test_AI_UT_001_01_clip_swimmer_reacquired_after_two_second_gap_keeps_original_id(self):
        # Measurements from 2 người drown gần_1.MOV, sampled at 5 Hz.
        tracking = tracker()
        people = [[943.2, 461.47, 1105.1, 618.73, .9, 1], [830, 320, 950, 410, .9, 0]]
        original = int(observe(tracking, people)[0, 4])
        for _ in range(11):
            observe(tracking, [people[1]])
        result = observe(tracking, [people[1], [970.65, 519.81, 1099.1, 634.28, .62, 1]])
        self.assertIn(original, result[:, 4].astype(int))
        self.assertEqual(2, len(result))
        recovered = result[result[:, 4].astype(int) == original][0]
        np.testing.assert_allclose(recovered[:4], [970.65, 519.81, 1099.1, 634.28], atol=1e-3)

    def test_AI_UT_002_01_reacquisition_does_not_choose_between_two_lost_swimmers(self):
        tracking = tracker()
        people = [[10, 10, 50, 50, .9, 0], [20, 10, 60, 50, .9, 0]]
        originals = set(observe(tracking, people)[:, 4].astype(int))
        for _ in range(10): observe(tracking, [])
        # Exercise the rescue hook only; regular IoU assignment is outside this test.
        tracking._first_association = lambda pool, detections, activated, refind: (list(range(len(pool))), list(range(len(detections))))
        observe(tracking, [[15, 10, 55, 50, .65, 1]])
        result = observe(tracking, [[15, 10, 55, 50, .65, 1]])
        self.assertNotIn(int(result[0, 4]), originals)

    def test_AI_UT_003_01_real_two_swimmer_clip_keeps_both_confirmed_identities(self):
        fixture = json.loads((Path(__file__).parent / 'fixtures/two_swimmers_detections.json').read_text())
        for step in (1, 2, 3):
            with self.subTest(sample_step=step):
                tracking = tracker()
                original_ids = None
                for frame in fixture['frames'][::step]:
                    result = observe(tracking, frame['detections'], frame['time'])
                    ids = set(result[:, 4].astype(int)) if len(result) else set()
                    if original_ids is None:
                        original_ids = ids
                        self.assertEqual(2, len(ids))
                    self.assertTrue(ids.issubset(original_ids), f"Identity changed at source time {frame['time']}s: {ids}")

    def test_AI_UT_004_01_fast_inference_does_not_expire_a_two_second_occlusion_after_30_updates(self):
        tracking = tracker()
        person = [[10, 10, 50, 50, .9, 0]]
        original = int(observe(tracking, person, 0)[0, 4])
        for index in range(1, 121): observe(tracking, [], index / 60)
        result = observe(tracking, person, 2.1)
        self.assertEqual([original], result[:, 4].astype(int).tolist())

    def test_AI_UT_005_01_sparse_inference_does_not_reuse_identity_after_source_time_expiry(self):
        tracking = tracker()
        person = [[10, 10, 50, 50, .9, 0]]
        original = int(observe(tracking, person, 0)[0, 4])
        observe(tracking, person, 6)
        result = observe(tracking, person, 6.2)
        self.assertNotIn(original, result[:, 4].astype(int).tolist())

    def test_AI_UT_006_01_fast_motion_after_a_missed_frame_preserves_identity_and_current_box(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 30, 30, .9, 0]])[0, 4])
        observe(tracking, [])
        result = observe(tracking, [[24, 10, 44, 30, .65, 1]])
        self.assertEqual([original], result[:, 4].astype(int).tolist())
        np.testing.assert_allclose(result[0, :4], [24, 10, 44, 30], atol=1e-5)

    def test_AI_UT_007_01_body_to_off_center_head_preserves_identity(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 90, .9, 0]])[0, 4])
        result = observe(tracking, [[35, 12, 65, 42, .65, 1]])
        self.assertEqual([original], result[:, 4].astype(int).tolist())

    def test_AI_UT_008_01_motion_rescue_does_not_choose_between_nearby_people(self):
        tracking = tracker()
        result = observe(tracking, [[10, 10, 30, 30, .9, 0], [38, 10, 58, 30, .9, 0]])
        originals = set(result[:, 4].astype(int))
        observe(tracking, [])
        observe(tracking, [[24, 10, 44, 30, .65, 1]])
        result = observe(tracking, [[24, 10, 44, 30, .65, 1]])
        self.assertEqual(1, len(result))
        self.assertNotIn(int(result[0, 4]), originals)

    def test_AI_UT_009_01_output_box_is_current_measurement_while_id_remains_stable(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 90, .9, 0]])[0, 4])
        for x in (20, 30, 40):
            result = observe(tracking, [[x, 10, x + 80, 90, .9, 0]])
            self.assertEqual(original, int(result[0, 4]))
            np.testing.assert_allclose(result[0, :4], [x, 10, x + 80, 90], atol=1e-5)

    def test_AI_UT_010_01_nested_duplicate_does_not_spawn_id_then_replace_body_track(self):
        tracking = tracker()
        body = [10, 10, 90, 90, .9, 0]
        original = int(observe(tracking, [body])[0, 4])
        for _ in range(5):
            result = observe(tracking, [body, [30, 30, 67, 67, .4, 0]])
            self.assertEqual([original], result[:, 4].astype(int).tolist())
        for _ in range(5):
            result = observe(tracking, [[30, 30, 67, 67, .65, 0]])
            self.assertEqual([original], result[:, 4].astype(int).tolist())

    def test_AI_UT_011_01_short_gap_relinks_unique_nested_observation_without_inventing_missing_boxes(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 90, .9, 0]])[0, 4])
        self.assertEqual(0, len(observe(tracking, [])))
        result = observe(tracking, [[30, 30, 67, 67, .65, 1]])
        self.assertEqual(original, int(result[0, 4]))
        self.assertEqual(1, int(result[0, 6]))  # Normal/drowning đổi nhãn không phải đổi người.

    def test_AI_UT_012_01_long_gap_does_not_use_geometry_fallback_to_transfer_old_identity(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 90, .9, 0]])[0, 4])
        for _ in range(5):
            self.assertEqual(0, len(observe(tracking, [])))
        observe(tracking, [[30, 30, 67, 67, .65, 0]])
        result = observe(tracking, [[30, 30, 67, 67, .65, 0]])
        self.assertNotEqual(original, int(result[0, 4]))

    def test_AI_UT_013_01_ambiguous_nested_observation_does_not_choose_between_two_existing_people(self):
        tracking = tracker()
        result = observe(tracking, [[10, 10, 90, 90, .9, 0], [20, 10, 100, 90, .9, 0]])
        originals = set(result[:, 4].astype(int))
        self.assertEqual(2, len(originals))
        observe(tracking, [[35, 30, 72, 67, .65, 0]])
        result = observe(tracking, [[35, 30, 72, 67, .65, 0]])
        self.assertEqual(1, len(result))
        self.assertNotIn(int(result[0, 4]), originals)

    def test_AI_UT_014_01_two_established_nested_tracks_are_never_merged(self):
        tracking = tracker()
        people = [[10, 10, 90, 90, .9, 0], [30, 30, 67, 67, .8, 0]]
        originals = set(observe(tracking, people)[:, 4].astype(int))
        self.assertEqual(2, len(originals))
        for _ in range(5):
            self.assertEqual(originals, set(observe(tracking, people)[:, 4].astype(int)))

    def test_AI_UT_015_01_another_person_nearby_can_start_a_separate_track(self):
        tracking = tracker()
        body = [10, 10, 90, 90, .9, 0]
        original = int(observe(tracking, [body])[0, 4])
        people = [body, [75, 0, 110, 35, .7, 0]]
        observe(tracking, people)
        result = observe(tracking, people)
        self.assertEqual(2, len(result))
        self.assertIn(original, result[:, 4].astype(int))

    def test_AI_UT_016_01_higher_confidence_nested_detection_is_not_suppressed_as_duplicate(self):
        tracking = tracker()
        body = [10, 10, 90, 90, .6, 0]
        original = int(observe(tracking, [body])[0, 4])
        people = [body, [30, 30, 67, 67, .95, 0]]
        observe(tracking, people)
        result = observe(tracking, people)
        self.assertEqual(2, len(result))
        self.assertIn(original, result[:, 4].astype(int))


if __name__ == '__main__':
    unittest.main()

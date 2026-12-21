"""Regression tests for ByteTrack identity continuity; no model inference or alert writes."""
import unittest
import sys
import json
from pathlib import Path
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / 'backend/ai'))

import numpy as np
from ultralytics.engine.results import Boxes
from worker import CameraTracker


def tracker():
    return CameraTracker(SimpleNamespace(track_high_thresh=.25, track_low_thresh=.1,
        new_track_thresh=.25, track_buffer=30, match_thresh=.8, fuse_score=True))


def observe(tracking, rows, observed_at=None):
    return tracking.update(Boxes(np.asarray(rows, dtype=np.float32).reshape(-1, 6), (120, 160)).numpy(), observed_at=observed_at)


class TrackingContinuityTests(unittest.TestCase):
    def test_live_h264_jpeg_low_score_body_and_high_score_head_do_not_start_another_person(self):
        fixture = json.loads((Path(__file__).resolve().parents[1] / 'fixtures/v7_live_codec_split_parts.json').read_text())
        variants = [(f'step-{step}-phase-{phase}', list(range(phase, len(fixture['frames']), step)))
                    for step in (1, 2, 3, 4) for phase in range(step)]
        for pattern in [(1, 2, 3), (1, 3, 2, 2, 1), (2, 3, 1, 3, 1, 1)]:
            for phase in range(3):
                indices = []
                index, tick = phase, 0
                while index < len(fixture['frames']):
                    indices.append(index)
                    index += pattern[tick % len(pattern)]
                    tick += 1
                variants.append((f'jitter-{pattern}-{phase}', indices))
        for name, indices in variants:
            with self.subTest(cadence=name):
                tracking = tracker()
                original_ids = None
                for index in indices:
                    frame = fixture['frames'][index]
                    rows = np.asarray(frame['detections'], dtype=np.float32).reshape(-1, 6)
                    result = tracking.update(Boxes(rows, tuple(fixture['imageShape'])).numpy(), observed_at=frame['time'])
                    ids = {int(row[4]) for row in result if 500 < (row[0] + row[2]) / 2 < 800 and row[1] > 220}
                    if original_ids is None:
                        original_ids = ids
                        self.assertEqual(2, len(ids))
                    self.assertTrue(ids.issubset(original_ids), f"New identity in live codec trace at {frame['time']}: {ids}")
                    if name == 'step-1-phase-0' and abs(frame['time'] - 19.36) < .001:
                        strongest = max((row for row in rows if row[0] > 640 and row[1] > 220), key=lambda row: row[4])
                        near = [row for row in result if 640 < row[0] < 800]
                        self.assertEqual(1, len(near))
                        np.testing.assert_allclose(near[0][:4], strongest[:4])
                        self.assertAlmostEqual(float(near[0][5]), float(strongest[4]))
                        self.assertEqual(int(near[0][6]), int(strongest[5]))

    def test_v7_video5_nested_parts_do_not_create_alternating_person_ids(self):
        fixture = json.loads((Path(__file__).resolve().parents[1] / 'fixtures/v7_video5_nested_parts.json').read_text())
        for step in (1, 2, 3):
            with self.subTest(sample_step=step):
                tracking = tracker()
                original_ids = None
                for frame in fixture['frames'][::step]:
                    rows = np.asarray(frame['detections'], dtype=np.float32).reshape(-1, 6)
                    result = tracking.update(Boxes(rows, tuple(fixture['imageShape'])).numpy(), observed_at=frame['time'])
                    ids = {int(row[4]) for row in result}
                    if original_ids is None:
                        original_ids = ids
                        self.assertEqual(2, len(ids))
                    self.assertTrue(ids.issubset(original_ids), f"Duplicate identity at {frame['time']}: {ids}")

    def test_source_time_short_occlusion_with_body_to_head_change_keeps_identity(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 110, .9, 1]], 0)[0, 4])
        observe(tracking, [], .5)
        observe(tracking, [], 1)
        head = [[30, 15, 65, 45, .9, 1]]
        observe(tracking, head, 1.5)
        result = observe(tracking, head, 1.6)
        self.assertEqual([original], result[:, 4].astype(int).tolist())

    def test_occluded_body_reacquires_from_measured_history_before_the_last_head_box(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 110, .9, 1]], 0)[0, 4])
        observe(tracking, [[30, 15, 65, 45, .9, 1]], .1)
        observe(tracking, [], 1)
        observe(tracking, [], 3)
        result = observe(tracking, [[12, 12, 92, 112, .9, 1]], 3.6)
        self.assertEqual([original], result[:, 4].astype(int).tolist())

    def test_modest_shift_after_one_second_uses_unique_measured_owner(self):
        for gap, keep in [(1.1, True), (3, False)]:
            with self.subTest(gap=gap):
                tracking = tracker()
                original = int(observe(tracking, [[20, 30, 60, 50, .9, 1]], 0)[0, 4])
                observe(tracking, [], .5)
                observe(tracking, [[17, 12, 67, 34, .9, 1]], gap)
                result = observe(tracking, [[17, 12, 67, 34, .9, 1]], gap + .1)
                self.assertEqual(keep, original == int(result[0, 4]))

    def test_modest_shift_after_occlusion_does_not_choose_between_two_missing_people(self):
        tracking = tracker()
        originals = set(observe(tracking, [[20, 30, 60, 50, .9, 1], [25, 30, 65, 50, .9, 1]], 0)[:, 4].astype(int))
        observe(tracking, [], .5)
        observe(tracking, [[18, 14, 68, 36, .9, 1]], 1.1)
        result = observe(tracking, [[18, 14, 68, 36, .9, 1]], 1.2)
        self.assertNotIn(int(result[0, 4]), originals)

    def test_adjacent_head_to_body_transition_does_not_claim_equal_sized_neighbour(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 30, 30, .9, 1]], 0)[0, 4])
        observe(tracking, [[10, 35, 30, 55, .9, 1]], .1)
        result = observe(tracking, [[10, 35, 30, 55, .9, 1]], .2)
        self.assertNotIn(original, result[:, 4].astype(int).tolist())

    def test_source_time_ambiguous_heads_after_occlusion_do_not_choose_a_person(self):
        tracking = tracker()
        originals = set(observe(tracking, [[10, 10, 90, 110, .9, 1],
                                          [20, 10, 100, 110, .9, 1]], 0)[:, 4].astype(int))
        observe(tracking, [], 1)
        observe(tracking, [[35, 15, 70, 45, .9, 1]], 1.5)
        result = observe(tracking, [[35, 15, 70, 45, .9, 1]], 1.6)
        self.assertNotIn(int(result[0, 4]), originals)

    def test_source_time_part_reacquisition_does_not_extend_to_long_gaps(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 110, .9, 1]], 0)[0, 4])
        observe(tracking, [], 2)
        observe(tracking, [[30, 15, 65, 45, .9, 1]], 2.6)
        result = observe(tracking, [[30, 15, 65, 45, .9, 1]], 2.7)
        self.assertNotIn(original, result[:, 4].astype(int).tolist())

    def test_source_time_short_occlusion_reacquires_two_separate_swimmers_independently(self):
        tracking = tracker()
        people = [[10, 10, 90, 110, .9, 1], [110, 10, 190, 110, .9, 1]]
        originals = observe(tracking, people, 0)[:, 4].astype(int).tolist()
        observe(tracking, [], 1)
        result = observe(tracking, [[30, 15, 65, 45, .9, 1], [130, 15, 165, 45, .9, 1]], 1.5)
        self.assertEqual(originals, result[:, 4].astype(int).tolist())

    def test_v7_recorded_25fps_swimmer_measurements_keep_the_original_two_identities(self):
        fixture = json.loads((Path(__file__).resolve().parents[1] / 'fixtures/v7_two_swimmers_25fps.json').read_text())
        tracking = tracker()
        original_ids = None
        for frame in fixture['frames']:
            rows = np.asarray(frame['detections'], dtype=np.float32).reshape(-1, 6)
            result = tracking.update(Boxes(rows, tuple(fixture['imageShape'])).numpy(), observed_at=frame['time'])
            # These two swimmers occupy this region throughout the recorded
            # sequence. Far-wall detections remain independently tracked.
            swimmer_ids = {int(row[4]) for row in result
                           if 500 < (row[0] + row[2]) / 2 < 800 and 220 < (row[1] + row[3]) / 2 < 450}
            if original_ids is None:
                original_ids = swimmer_ids
                self.assertEqual(2, len(original_ids))
            self.assertTrue(swimmer_ids.issubset(original_ids),
                            f"New identity for an already tracked swimmer at {frame['time']}: {swimmer_ids}")

    def test_head_body_fragment_keeps_identity_and_uses_strongest_current_class(self):
        tracking = tracker()
        full = [[10, 10, 90, 110, .9, 1]]
        original = int(observe(tracking, full, 0)[0, 4])
        observe(tracking, full, .1)
        observe(tracking, [[25, 55, 75, 100, .7, 1]], .2)
        result = observe(tracking, [[25, 55, 75, 100, .55, 1], [30, 25, 65, 65, .95, 0]], .3)
        self.assertEqual([original], result[:, 4].astype(int).tolist())
        self.assertEqual(0, int(result[0, 6]))
        self.assertAlmostEqual(.95, float(result[0, 5]), places=5)
        np.testing.assert_allclose(result[0, :4], [30, 25, 65, 65])
        self.assertEqual([original], observe(tracking, [[30, 25, 65, 65, .9, 1]], .4)[:, 4].astype(int).tolist())

    def test_confirmed_new_track_exposes_current_geometry_not_its_birth_box(self):
        tracking = tracker()
        observe(tracking, [[10, 10, 30, 30, .9, 0]], 0)
        observe(tracking, [[10, 10, 30, 30, .9, 0], [70, 10, 90, 30, .95, 0]], .1)
        result = observe(tracking, [[10, 10, 30, 30, .9, 0], [73, 10, 93, 30, .95, 0]], .2)
        self.assertEqual(2, len(result))
        np.testing.assert_allclose(result[result[:, 0] > 50][0, :4], [73, 10, 93, 30])

    def test_separated_candidates_do_not_get_collapsed_into_one_old_person(self):
        tracking = tracker()
        original = int(observe(tracking, [[10, 10, 90, 90, .9, 0]], 0)[0, 4])
        people = [[10, 10, 45, 45, .8, 0], [55, 55, 90, 90, .8, 0]]
        observe(tracking, people, .1)
        result = observe(tracking, people, .2)
        self.assertEqual(2, len(result))
        self.assertNotIn(original, result[:, 4].astype(int).tolist())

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
        fixture = json.loads((Path(__file__).resolve().parents[1] / 'fixtures/two_swimmers_detections.json').read_text())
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

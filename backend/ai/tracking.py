"""ByteTrack identity continuity for one camera; no inference or risk classification.

Ownership candidates use real measured geometry and source time. An ambiguous
candidate never transfers an established person's identity to a guessed owner.
"""
import numpy as np
from ultralytics.trackers.basetrack import TrackState
from ultralytics.trackers.byte_tracker import BYTETracker

import tracking_geometry as geometry


class CameraTracker(BYTETracker):
    MAX_OCCLUSION_SECONDS = 5
    FRAGMENT_HISTORY_SECONDS = 1
    MAX_PART_REACQUISITION_SECONDS = 2.5

    # Pure geometric gates are separate from track lifecycle and ownership.
    _nested_observation = staticmethod(geometry.nested_observation)
    _compatible_parts = staticmethod(geometry.compatible_parts)
    _adjacent_part_observation = staticmethod(geometry.adjacent_part_observation)
    _occluded_motion_observation = staticmethod(geometry.occluded_motion_observation)
    _occluded_part_observation = staticmethod(geometry.occluded_part_observation)
    _reacquired_observation = staticmethod(geometry.reacquired_observation)
    _continuous_observation = staticmethod(geometry.continuous_observation)

    def update(self, results, img=None, feats=None, observed_at=None, **kwargs):
        if observed_at is not None and not np.isfinite(observed_at):
            raise ValueError('Invalid observation timestamp')
        self.observed_at = observed_at
        self.measurement_time = observed_at if observed_at is not None else (self.frame_id + 1) / 30
        self.frame_boxes = results.xyxy
        if observed_at is not None:
            # The inference rate varies with load. Expire identities using the
            # source clock, rather than treating 30 updates as a fixed duration.
            for name in ('tracked_stracks', 'lost_stracks'):
                retained = []

                for track in getattr(self, name):
                    last = getattr(track, 'observed_at', observed_at)
                    if observed_at - last > self.MAX_OCCLUSION_SECONDS:
                        track.mark_removed()
                        self.removed_stracks.append(track)
                    else:
                        retained.append(track)
                setattr(self, name, retained)
        super().update(results, img, feats, **kwargs)
        for track in self.tracked_stracks:
            if track.frame_id != self.frame_id:
                continue
            # The base unconfirmed-association path calls STrack.update directly,
            # so refresh geometry there too instead of reusing the birth box.
            track.observation_box = self.frame_boxes[int(track.idx)].copy()
            if observed_at is not None:
                track.observed_at = observed_at
            history = [(t, box) for t, box in getattr(track, 'observation_history', [])
                       if 0 <= self.measurement_time - t <= self.FRAGMENT_HISTORY_SECONDS]
            track.observation_history = (history + [(self.measurement_time, track.observation_box.copy())])[-64:]
        return self._format_output()

    def _remove_stale_lost(self, removed):
        if getattr(self, 'observed_at', None) is None:
            return super()._remove_stale_lost(removed)
        for track in self.lost_stracks:
            if self.observed_at - getattr(track, 'observed_at', self.observed_at) > self.MAX_OCCLUSION_SECONDS:
                track.mark_removed()
                removed.append(track)

    def _can_rescue(self, track, detection):
        box = getattr(track, 'observation_box', track.xyxy)
        now, last = getattr(self, 'observed_at', None), getattr(
            track, 'observed_at', None)
        if now is not None and last is not None:
            gap = now - last
            # Shape changes can make the last small head box a poor match for
            # the next body observation. Use only recent measured geometry;
            # the mutually unique ownership check below still governs linking.
            recent = [previous for timestamp, previous in getattr(track, 'observation_history', [])
                      if 0 <= now - timestamp <= self.FRAGMENT_HISTORY_SECONDS]
            reacquisition = [previous for timestamp, previous in getattr(track, 'observation_history', [])
                             if 0 <= last - timestamp <= self.FRAGMENT_HISTORY_SECONDS
                             and 0 <= now - timestamp <= self.MAX_OCCLUSION_SECONDS]
            return (0 <= gap <= 1 and any(self._continuous_observation(previous, detection.xyxy)
                                         for previous in [box, *recent])
                    or 0 <= gap <= .5 and self._adjacent_part_observation(box, detection.xyxy)
                    or 1 < gap <= self.MAX_OCCLUSION_SECONDS
                    and any(self._reacquired_observation(previous, detection.xyxy)
                            for previous in [box, *reacquisition])
                    or 1 < gap <= self.MAX_PART_REACQUISITION_SECONDS
                    and self._occluded_part_observation(box, detection.xyxy)
                    or .2 <= gap <= self.MAX_PART_REACQUISITION_SECONDS and track.state == TrackState.Lost
                    and self._occluded_motion_observation(box, detection.xyxy))
        gap = self.frame_id - track.frame_id
        return (gap <= 3 and self._continuous_observation(box, detection.xyxy)
                or 3 < gap <= min(15, self.max_frames_lost) and self._reacquired_observation(box, detection.xyxy))

    def _apply_match(self, track, detection, activated, refind):

        observation = detection.xyxy.copy()

        super()._apply_match(track, detection, activated, refind)
        track.observation_box = observation

    def _second_association(self, pool, unmatched, detections, activated, refind, lost):
        # ByteTrack's low-score pass only sees tracks still marked Tracked.
        # A brief miss changes that state to Lost, even if the next frame has a
        # low-score observation of the same swimmer. Rescue unique geometry
        # before the standard IoU pass; never create an ID from low scores.
        remaining, low = self._post_first_association(
            pool, detections, unmatched, list(range(len(detections))), activated, refind)
        return super()._second_association(pool, remaining, [detections[i] for i in low], activated, refind, lost)

    def _unconfirmed_association(self, unconfirmed, unmatched, detections, activated, removed):
        # A tentative part born on a difficult frame must be checked against
        # this frame's measured owners BEFORE ByteTrack confirms its new ID.
        # Checking only _init_new_tracks is too late: confirmation bypasses it.
        owners = list({track.track_id: track for track in
                       self.tracked_stracks + self.lost_stracks + activated
                       if track.is_activated and track.frame_id == self.frame_id}.values())
        remaining = [di for di in unmatched if not self._absorb_fragment(detections[di], owners)]
        return super()._unconfirmed_association(unconfirmed, remaining, detections, activated, removed)


    def _format_output(self):
        rows = []

        for track in self.tracked_stracks:
            if not track.is_activated:
                continue
            row = track.result
            if track.frame_id == self.frame_id and hasattr(track, 'observation_box'):

                row[:4] = track.observation_box.tolist()
            rows.append(row)
        return np.asarray(rows, dtype=np.float32)


    def _post_first_association(self, pool, detections, u_track, u_detection, activated, refind):


        if len(u_track) == 0 or len(u_detection) == 0:
            return u_track, u_detection
        candidates = [(ti, di) for ti, track in enumerate(pool) for di, detection in enumerate(detections)
                      if track.is_activated and self._can_rescue(track, detection)]
        track_counts, detection_counts = {}, {}
        for ti, di in candidates:
            track_counts[ti] = track_counts.get(ti, 0) + 1
            detection_counts[di] = detection_counts.get(di, 0) + 1
        matched_tracks, matched_detections = set(), set()
        # Several V7 boxes can be parts of the one recently observed person.
        # Resolve a one-owner fragment set before it becomes several tentative
        # tracks. If any part also fits another established person, keep the
        # original ambiguity rule and do not choose an identity.
        for ti in u_track:
            parts = [di for owner, di in candidates if owner == ti and di in u_detection]
            if len(parts) < 2 or any(detection_counts[di] != 1 for di in parts):
                continue
            if not all(self._compatible_parts(detections[first].xyxy, detections[second].xyxy)
                       for index, first in enumerate(parts) for second in parts[index + 1:]):
                continue
            strongest = max(parts, key=lambda di: detections[di].score)
            self._apply_match(pool[ti], detections[strongest], activated, refind)
            matched_tracks.add(ti)
            matched_detections.update(parts)
        for ti, di in candidates:
            if ti not in u_track or di not in u_detection:
                continue
            if track_counts[ti] != 1 or detection_counts[di] != 1:
                continue
            self._apply_match(pool[ti], detections[di], activated, refind)
            matched_tracks.add(ti)
            matched_detections.add(di)
        return ([ti for ti in u_track if ti not in matched_tracks],
                [di for di in u_detection if di not in matched_detections])


    def _absorb_fragment(self, detection, observed_tracks):
        owners = [track for track in observed_tracks
                  if track.is_activated and track.frame_id == self.frame_id
                  and (track.cls == detection.cls and track.score >= detection.score
                       and np.prod(track.xyxy[2:] - track.xyxy[:2]) > np.prod(detection.xyxy[2:] - detection.xyxy[:2])
                       and self._nested_observation(track.xyxy, detection.xyxy)
                       or self._observed_fragment(track, detection))]
        if len(owners) != 1:
            return False
        if detection.score > owners[0].score:
            # Keep one identity and the strongest real observation. Do not apply
            # a second Kalman update for another part of the same person.
            owners[0].score = detection.score
            owners[0].cls = detection.cls
            owners[0].idx = detection.idx
            owners[0].observation_box = detection.xyxy.copy()
        return True

    def _init_new_tracks(self, u_detection, detections, activated, refind=None):

        remaining = []
        for di in u_detection:
            detection = detections[di]


            if not self._absorb_fragment(detection, activated + (refind or [])):
                remaining.append(di)
        for di in remaining:
            detections[di].observation_box = detections[di].xyxy.copy()
        super()._init_new_tracks(remaining, detections, activated, refind)

    def _observed_fragment(self, track, detection):
        """Associate head/body fragments only with recent measured ownership.

        V7 can split a previously measured body into two overlapping parts. The
        parts are not necessarily nested in each other, so ordinary nested-box
        suppression misses them. Require recent larger measured geometry that
        supports their combined footprint. The caller still requires a unique
        owner; established people are never merged here.
        """
        current = self.frame_boxes[int(track.idx)]
        candidate = detection.xyxy
        sizes = np.array([current[2:] - current[:2], candidate[2:] - candidate[:2]])
        if not np.isfinite(sizes).all() or (sizes <= 0).any():
            return False
        intersection = np.maximum(0, np.minimum(current[2:], candidate[2:]) - np.maximum(current[:2], candidate[:2])).prod()
        areas = sizes.prod(axis=1)
        split_parts = self._compatible_parts(current, candidate) and intersection / areas.min() < .7
        if not split_parts and not self._continuous_observation(current, candidate):
            return False
        for other in self.tracked_stracks + self.lost_stracks:
            if other.track_id != track.track_id and other.is_activated and self._can_rescue(other, detection):
                return False
        history = [(timestamp, previous) for timestamp, previous in getattr(track, 'observation_history', [])
                   if 0 <= self.measurement_time - timestamp <= self.FRAGMENT_HISTORY_SECONDS]
        # A stable full-body measurement can coexist with a stronger box for an
        # off-centre body part. Requiring an even larger historical box misses
        # this case and creates a second established ID which later alternates
        # with the first. Require repeated measured ownership before suppressing
        # a birth; concentric new people and competing established owners remain
        # independent, including high-confidence nested detections at startup.
        large, small = (current, candidate) if areas[0] >= areas[1] else (candidate, current)
        large_size = large[2:] - large[:2]
        offset = np.linalg.norm((large[:2] + large[2:] - small[:2] - small[2:]) / 2) / np.linalg.norm(large_size)
        if (len(history) >= 4 and history[-1][0] - history[0][0] >= .25
                and areas.min() / areas.max() <= .4 and intersection / areas.min() >= .95
                and .12 <= offset <= .30):
            supporting = 0
            for _, previous in history:
                coverage = [np.maximum(0, np.minimum(previous[2:], box[2:]) - np.maximum(previous[:2], box[:2])).prod()
                            / np.prod(box[2:] - box[:2]) for box in (large, small)]
                if coverage[0] >= .5 and coverage[1] >= .65:
                    supporting += 1
            if supporting >= 1:
                return True
        for timestamp, previous in getattr(track, 'observation_history', []):
            if not 0 <= self.measurement_time - timestamp <= self.FRAGMENT_HISTORY_SECONDS:
                continue
            # Adjacent head/body boxes need a prior measured body that supports
            # their union, not a prior body 40% larger than the current body.
            # That condition wrongly birthed a head ID when the existing body
            # was matched in ByteTrack's low-score pass on live H264/JPEG input.
            reference_area = areas.min() if split_parts else areas.max()
            if np.prod(previous[2:] - previous[:2]) < 1.4 * reference_area:
                continue
            covered = [np.maximum(0, np.minimum(previous[2:], box[2:]) - np.maximum(previous[:2], box[:2])).prod()
                       for box in (current, candidate)]
            if min(np.array(covered) / areas) >= .85:
                return True
            if split_parts:
                union = np.r_[np.minimum(current[:2], candidate[:2]), np.maximum(current[2:], candidate[2:])]
                previous_area = np.prod(previous[2:] - previous[:2])
                overlap = np.maximum(0, np.minimum(previous[2:], union[2:]) - np.maximum(previous[:2], union[:2])).prod()
                if np.prod(union[2:] - union[:2]) <= previous_area * 1.5 and overlap / previous_area >= .5:
                    return True
        return False

    @staticmethod
    def reset_id():
        # Ultralytics normally resets a process-global counter in each constructor.
        # With interleaved cameras that can reuse IDs still active in another tracker.
        # Keep IDs monotonic for the lifetime of this single-threaded worker instead.
        pass

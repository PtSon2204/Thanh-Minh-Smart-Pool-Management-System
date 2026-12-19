"""Pure box geometry used by the tracker association gates.

Keep these numeric operations explicit: thresholds and floating-point operation
order are covered by the recorded-video regressions. These gates propose owners;
the tracker still checks uniqueness before changing an identity.
"""
import numpy as np


def nested_observation(first, second):
    """Hai box gần đồng tâm, một box hầu như nằm trong box kia.

    Chỉ dùng để cứu ghép/bỏ birth trùng; không gộp hai ID đã được xác nhận.
    """
    first, second = np.asarray(first), np.asarray(second)

    if not np.isfinite(first).all() or not np.isfinite(second).all():
        return False
    # [x2 - x1, y2 - y1]
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if (sizes <= 0).any():
        return False

    areas = sizes.prod(axis=1)
    ratio = areas.min() / areas.max()
    intersection = np.maximum(0, np.minimum(
        first[2:], second[2:]) - np.maximum(first[:2], second[:2])).prod()
    centers = np.array([(first[:2] + first[2:]) / 2,
                       (second[:2] + second[2:]) / 2])
    center_distance = np.linalg.norm(
        centers[0] - centers[1]) / np.linalg.norm(sizes[areas.argmax()])
    return 0.20 <= ratio <= 0.70 and intersection / areas.min() >= 0.95 and center_distance <= 0.20


def compatible_parts(first, second):
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if not np.isfinite(sizes).all() or (sizes <= 0).any():
        return False
    overlap = np.maximum(0, np.minimum(first[2:], second[2:]) - np.maximum(first[:2], second[:2]))
    delta = np.abs((first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    gap = max(0, max(first[1], second[1]) - min(first[3], second[3]))
    return (overlap[0] / sizes[:, 0].min() >= .75 and gap / sizes[:, 1].max() <= .1
            and delta[0] / sizes[:, 0].max() <= .35 and delta[1] / sizes[:, 1].max() <= 1)


def adjacent_part_observation(first, second):
    """A newly visible body can lie just below its last measured head.

    Used only within half a source second and with mutually unique ownership.
    Equal-sized neighbouring swimmers are not a head/body transition.
    """
    first, second = np.asarray(first), np.asarray(second)
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if not np.isfinite(sizes).all() or (sizes <= 0).any():
        return False
    areas = sizes.prod(axis=1)
    distance = np.linalg.norm((first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    return (.05 <= areas.min() / areas.max() < .5
            and distance / np.linalg.norm(sizes[areas.argmax()]) <= .65
            and compatible_parts(first, second))


def occluded_motion_observation(first, second):
    """A modest measured shift must not become a new ID just after 1s.

    Only used for a genuinely Lost track after a bounded source-time gap.
    A returning head can be above the old waterline box without overlapping;
    ambiguous ownership still rejects it in the association pass.
    """
    first, second = np.asarray(first), np.asarray(second)
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if not np.isfinite(sizes).all() or (sizes <= 0).any():
        return False
    areas = sizes.prod(axis=1)
    distance = np.linalg.norm((first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    return (areas.min() / areas.max() >= .3
            and distance / np.linalg.norm(sizes[areas.argmax()]) <= .65)


def occluded_part_observation(first, second):
    """A short submersion can leave only the head of a measured body.

    Require almost complete containment and little relative displacement.
    This is only a candidate: the association pass still requires unique
    ownership in both directions and never merges established identities.
    """
    first, second = np.asarray(first), np.asarray(second)
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if not np.isfinite(sizes).all() or (sizes <= 0).any():
        return False
    areas = sizes.prod(axis=1)
    ratio = areas.min() / areas.max()
    intersection = np.maximum(0, np.minimum(first[2:], second[2:]) - np.maximum(first[:2], second[:2])).prod()
    distance = np.linalg.norm((first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    return (.12 <= ratio < .5 and intersection / areas.min() >= .95
            and distance / np.linalg.norm(sizes[areas.argmax()]) <= .30)


def reacquired_observation(first, second):
    """After a short occlusion, require strong overlap with the last measurement.

    Kalman velocity can drift while a swimmer is underwater. Do not extend
    the looser body/head rescue to old tracks or to ambiguous neighbours.
    """
    first, second = np.asarray(first), np.asarray(second)
    if not np.isfinite(first).all() or not np.isfinite(second).all():
        return False
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if (sizes <= 0).any():
        return False
    areas = sizes.prod(axis=1)
    intersection = np.maximum(0, np.minimum(first[2:], second[2:])
                              - np.maximum(first[:2], second[:2])).prod()
    union = areas.sum() - intersection
    distance = np.linalg.norm(
        (first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    return (areas.min() / areas.max() >= .5 and intersection / union >= .3
            and distance / np.linalg.norm(sizes[areas.argmax()]) <= .25)


def continuous_observation(first, second):
    """Rescue only recent, mutually unique measurements after IoU matching.

    Swimmer boxes change from body to head and move between sampled frames.
    Compare real measurements, not the Kalman prediction after missed frames.
    Class changes (normal/drowning) must not change the person's identity.
    """
    first, second = np.asarray(first), np.asarray(second)
    sizes = np.array([first[2:] - first[:2], second[2:] - second[:2]])
    if not np.isfinite(sizes).all() or (sizes <= 0).any():
        return False
    areas = sizes.prod(axis=1)
    intersection = np.maximum(0, np.minimum(first[2:], second[2:])
                              - np.maximum(first[:2], second[:2])).prod()
    distance = np.linalg.norm(
        (first[:2] + first[2:] - second[:2] - second[2:]) / 2)
    scale = np.linalg.norm(sizes[areas.argmax()])
    ratio = areas.min() / areas.max()
    if ratio >= .5:
        return distance / scale <= .5 and intersection / areas.min() >= .1
    return ratio >= .12 and intersection / areas.min() >= .7 and distance / scale <= .45

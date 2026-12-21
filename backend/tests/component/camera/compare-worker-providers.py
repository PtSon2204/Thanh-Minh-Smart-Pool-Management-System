"""Compare provider numerics on unlabelled video frames; not accuracy evaluation."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys

os.environ.setdefault('OMP_NUM_THREADS', '2')
os.environ.setdefault('MKL_NUM_THREADS', '2')
ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / 'backend/ai'))
import cv2
import numpy as np
import onnxruntime as ort
from collections import Counter
from worker import Detector


class CaptureOutput:
    def __init__(self, session):
        self.session = session
        self.output = None

    def __getattr__(self, name):
        return getattr(self.session, name)

    def run(self, *args, **kwargs):
        result = self.session.run(*args, **kwargs)
        self.output = result[0].copy()
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--reference', type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    cv2.setNumThreads(2)
    factory = ort.InferenceSession
    def profiled_session(*values, **options):
        options['sess_options'].enable_profiling = True
        options['sess_options'].profile_file_prefix = str(args.output / 'ort-profile')
        return factory(*values, **options)
    if args.reference:
        ort.InferenceSession = profiled_session
    try:
        detector = Detector(str(ROOT / 'model/V7_best.onnx'))
    finally:
        ort.InferenceSession = factory
    session = CaptureOutput(detector.session)
    detector.session = session
    frames = []
    tensors = {}
    videos = sorted((ROOT / 'tools/camera-simulator/videos').glob('*.mp4'))
    videos += sorted((ROOT / 'tools/camera-simulator/videos').glob('*.MOV'))
    for clip_index, video in enumerate(videos):
        capture = cv2.VideoCapture(str(video))
        if not capture.isOpened():
            raise RuntimeError(f'Cannot open validation video: {video.name}')
        duration = capture.get(cv2.CAP_PROP_FRAME_COUNT) / capture.get(cv2.CAP_PROP_FPS)
        try:
            for index in range(1, 11):
                timestamp = duration * index / 11
                capture.set(cv2.CAP_PROP_POS_MSEC, timestamp * 1000)
                ok, image = capture.read()
                if not ok:
                    raise RuntimeError('Cannot decode validation frame')
                h, w = image.shape[:2]
                scale = min(1280 / w, 720 / h, 1)
                image = cv2.resize(image, (round(w * scale), round(h * scale)))
                ok, jpeg = cv2.imencode('.jpg', image, [cv2.IMWRITE_JPEG_QUALITY, 90])
                if not ok:
                    raise RuntimeError('Cannot encode validation frame')
                image = cv2.imdecode(jpeg, cv2.IMREAD_COLOR)
                key = f'clip{clip_index}-frame{index}'
                detected = detector.infer(image, str(clip_index), timestamp)
                tensors[key] = session.output
                frames.append({'key': key, 'video': video.name, 'timestampSeconds': timestamp,
                               'inputSha256': hashlib.sha256(image.tobytes()).hexdigest(),
                               'detections': detected})
        finally:
            capture.release()
    report = {'python': sys.executable, 'provider': session.get_providers(),
              'modelSha256': hashlib.sha256((ROOT / 'model/V7_best.onnx').read_bytes()).hexdigest(),
              'frames': frames, 'scope': 'Numerical and tracked-output parity; videos are unlabelled.'}
    np.savez_compressed(args.output / 'outputs.npz', **tensors)
    if args.reference:
        profile_path = session.end_profiling()
        events = json.loads(Path(profile_path).read_text(encoding='utf-8'))
        report['profileKernelProviders'] = dict(Counter(
            event['args']['provider'] for event in events if event.get('args', {}).get('provider')))
        before = json.loads((args.reference / 'predictions.json').read_text(encoding='utf-8'))
        previous = {frame['key']: frame for frame in before['frames']}
        comparisons = []
        with np.load(args.reference / 'outputs.npz') as raw:
            for frame in frames:
                ref = previous[frame['key']]
                original = raw[frame['key']]
                output = tensors[frame['key']]
                same_tracks = [(x['trackId'], x['class']) for x in ref['detections']] == [(x['trackId'], x['class']) for x in frame['detections']]
                geometry_delta = max((abs(a - b) for left, right in zip(ref['detections'], frame['detections'])
                                      for a, b in zip(left['box'], right['box'])), default=0)
                confidence_delta = max((abs(left['confidence'] - right['confidence']) for left, right in zip(ref['detections'], frame['detections'])), default=0)
                comparisons.append({'key': frame['key'], 'sameInput': frame['inputSha256'] == ref['inputSha256'],
                                    'rawAllClose': bool(np.allclose(original, output, rtol=1e-3, atol=1e-3)),
                                    'maximumRawAbsoluteDifference': float(np.abs(original - output).max()),
                                    'sameTrackIdsAndClasses': same_tracks,
                                    'maximumNormalizedBoxDifference': geometry_delta,
                                    'maximumConfidenceDifference': confidence_delta})
        report['rawTensorTolerance'] = {'rtol': 1e-3, 'atol': 1e-3}
        report['comparison'] = comparisons
        report['sameModel'] = report['modelSha256'] == before['modelSha256']
        report['compatibleOnSample'] = report['sameModel'] and all(
            row['sameInput'] and row['rawAllClose'] and row['sameTrackIdsAndClasses']
            and row['maximumNormalizedBoxDifference'] < 1e-4 and row['maximumConfidenceDifference'] < 1e-4
            for row in comparisons)
    (args.output / 'predictions.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'frames': len(frames), 'providers': report['provider'],
                      'compatibleOnSample': report.get('compatibleOnSample')}))
    if args.reference and not report['compatibleOnSample']:
        raise SystemExit(1)


if __name__ == '__main__':
    main()

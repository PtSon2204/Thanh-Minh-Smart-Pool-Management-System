"""Compare encoded source rates on the same clip with real ONNX/tracking.

Offline component measurement: all decoded frames are analysed. This is not a
live scheduler, browser FPS, alert latency or labelled detection evaluation.
"""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import statistics
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[4]
os.environ.setdefault('OMP_NUM_THREADS', '2')
os.environ.setdefault('MKL_NUM_THREADS', '2')
sys.path.insert(0, str(ROOT / 'backend/ai'))
import cv2
from detection import Detector


def percentile(values, fraction):
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, int((len(ordered) - 1) * fraction))]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config', type=Path, default=ROOT / 'tools/camera-simulator/cameras.local.json')
    parser.add_argument('--seconds', type=float, default=20)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if not 1 <= args.seconds <= 120:
        parser.error('seconds must be 1..120')
    args.output.mkdir(parents=True, exist_ok=False)
    config = json.loads(args.config.read_text(encoding='utf-8-sig'))
    source = Path(config['cameras'][0]['videoPath'])
    if not source.is_absolute():
        source = args.config.resolve().parent / source
    probe = json.loads(subprocess.check_output(['ffprobe', '-v', 'error', '-select_streams', 'v:0',
        '-show_entries', 'stream=avg_frame_rate,r_frame_rate,width,height', '-of', 'json', str(source)]))['streams'][0]
    a, b = map(int, probe['avg_frame_rate'].split('/'))
    source_rate = a / b
    cv2.setNumThreads(2)
    model = ROOT / 'model/V7_best.onnx'
    detector = Detector(str(model))
    report = {'scope': __doc__, 'source': source.name, 'sourceMetadata': probe,
              'sourceSha256': hashlib.sha256(source.read_bytes()).hexdigest(),
              'modelSha256': hashlib.sha256(model.read_bytes()).hexdigest(),
              'providers': detector.session.get_providers(), 'seconds': args.seconds,
              'threads': 2, 'groundTruth': None, 'results': []}
    for label, rate in [('15', 15), ('25', 25), ('30', 30), ('source', source_rate)]:
        print(f'Start {label}: {rate:.4f} FPS', flush=True)
        encoded = args.output / f'{label}.mp4'
        started = time.perf_counter()
        subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-nostdin',
            '-threads', '1', '-filter_threads', '1', '-i', str(source), '-t', str(args.seconds),
            '-map', '0:v:0', '-an', '-c:v', 'libx264', '-preset', 'veryfast', '-tune', 'zerolatency',
            '-threads', '2', '-profile:v', 'baseline', '-pix_fmt', 'yuv420p', '-vf',
            "scale=w='min(1280,iw)':h='min(720,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            '-r', str(rate), '-g', str(max(1, math.ceil(rate / 2))),
            '-keyint_min', str(max(1, math.ceil(rate / 2))),
            '-sc_threshold', '0', '-bf', '0', str(encoded)], check=True)
        encode_seconds = time.perf_counter() - started
        # Decode H264 then JPEG qscale=2, matching the LIVE frame-pump format.
        decoded = args.output / f'{label}-jpeg.mkv'
        subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-nostdin', '-threads', '1',
            '-i', str(encoded), '-an', '-c:v', 'mjpeg', '-q:v', '2', '-threads', '1',
            '-fps_mode', 'passthrough', str(decoded)], check=True)
        capture = cv2.VideoCapture(str(decoded))
        try:
            ok, image = capture.read()
            if not ok:
                raise RuntimeError('No decoded frame')
            for index in range(5):
                detector.infer(image, 'warmup', index / rate)
            detector.trackers.clear()
            frames, costs, decode_costs, ids = [], [], [], set()
            index = 0
            started = time.perf_counter()
            while ok:
                infer_start = time.perf_counter()
                tracks = detector.infer(image, label, index / rate)
                costs.append((time.perf_counter() - infer_start) * 1000)
                ids.update(track['trackId'] for track in tracks)
                frames.append({'time': index / rate, 'detections': tracks})
                index += 1
                if index % 250 == 0:
                    print(f'{label}: {index} frames', flush=True)
                decode_start = time.perf_counter()
                ok, image = capture.read()
                decode_costs.append((time.perf_counter() - decode_start) * 1000)
            elapsed = time.perf_counter() - started
        finally:
            capture.release()
        confidence_frames = sum(any(d['confidence'] >= .6 for d in f['detections']) for f in frames)
        result = {'label': label, 'fps': rate, 'frames': len(frames),
            'encodedBytes': encoded.stat().st_size, 'encodeSeconds': encode_seconds,
            'inferenceMedianMs': statistics.median(costs), 'inferenceP95Ms': percentile(costs, .95),
            'decodeMedianMs': statistics.median(decode_costs), 'offlineAnalysisFps': len(frames) / elapsed,
            'inferenceMsPerSourceSecond': sum(costs) / (len(frames) / rate),
            'uniqueTrackIds': len(ids),
            'framesWithTracksPct': 100 * sum(bool(f['detections']) for f in frames) / len(frames),
            'framesWithConfidenceAtLeastPoint6Pct': 100 * confidence_frames / len(frames),
            'drowningObservations': sum(d['class'] == 'drowning' for f in frames for d in f['detections']),
            'note': 'Unique IDs are not ground-truth ID switches. Confidence .6 is a descriptive filter, not live DB thresholds.'}
        (args.output / f'{label}-trace.json').write_text(json.dumps(frames), encoding='utf-8')
        report['results'].append(result)
        (args.output / 'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
        print(json.dumps(result), flush=True)
    print('Completed: ' + str(args.output / 'results.json'), flush=True)


if __name__ == '__main__':
    main()

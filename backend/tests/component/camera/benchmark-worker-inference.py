"""Benchmark local worker stages, without RTSP, API calls or database writes."""
import argparse
import concurrent.futures
import hashlib
import json
import multiprocessing
import os
from pathlib import Path
import statistics
import time


class SessionTimer:
    def __init__(self, session):
        self.session = session
        self.elapsed = 0

    def __getattr__(self, name):
        return getattr(self.session, name)

    def run(self, *args, **kwargs):
        started = time.perf_counter()
        try:
            return self.session.run(*args, **kwargs)
        finally:
            self.elapsed += (time.perf_counter() - started) * 1000


class TrackerTimer:
    def __init__(self, tracker):
        self.tracker = tracker
        self.elapsed = 0

    def update(self, *args, **kwargs):
        started = time.perf_counter()
        try:
            return self.tracker.update(*args, **kwargs)
        finally:
            self.elapsed += (time.perf_counter() - started) * 1000


def measure(root, model, threads, provider, iterations, barrier):
    import sys
    os.environ['OMP_NUM_THREADS'] = str(threads)
    os.environ['MKL_NUM_THREADS'] = str(threads)
    os.environ['SAFETY_ORT_PROVIDER'] = provider
    sys.path.insert(0, str(Path(root) / 'backend/ai'))
    import cv2
    import numpy as np
    from worker import Detector
    cv2.setNumThreads(threads)
    detector = Detector(model)
    actual_providers = detector.session.get_providers()
    detector.session = SessionTimer(detector.session)
    image = cv2.imread(str(Path(root) / 'frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg'))
    if image is None:
        raise RuntimeError('Missing benchmark image')
    image = cv2.resize(image, (1280, 720))
    ok, encoded = cv2.imencode('.jpg', image)
    if not ok:
        raise RuntimeError('JPEG encode failed')
    for index in range(3):
        detector.infer(image, 'benchmark', index * .1)
    tracker = TrackerTimer(detector.trackers['benchmark'])
    detector.trackers['benchmark'] = tracker
    # All camera workers must finish model loading and warmup before measurement.
    barrier.wait(timeout=120)
    rows = []
    for index in range(iterations):
        started = time.perf_counter()
        decoded = cv2.imdecode(np.asarray(encoded), cv2.IMREAD_COLOR)
        decoded_at = time.perf_counter()
        ort_before, track_before = detector.session.elapsed, tracker.elapsed
        detections = detector.infer(decoded, 'benchmark', (index + 3) * .1)
        finished = time.perf_counter()
        infer = (finished - decoded_at) * 1000
        ort = detector.session.elapsed - ort_before
        tracking = tracker.elapsed - track_before
        rows.append({'decodeMs': (decoded_at - started) * 1000,
                     'onnxMs': ort, 'trackingMs': tracking,
                     'otherPrePostprocessMs': max(0, infer - ort - tracking),
                     'inferMs': infer, 'totalMs': (finished - started) * 1000,
                     'detectionCount': len(detections)})
    return {'providers': actual_providers, 'threads': threads, 'samples': rows}


def main():
    root = Path(__file__).resolve().parents[4]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--threads', type=int, nargs='+', default=[1, 2, 3, 4])
    parser.add_argument('--cameras', type=int, default=1)
    parser.add_argument('--iterations', type=int, default=12)
    parser.add_argument('--provider', default='CPUExecutionProvider')
    parser.add_argument('--model', type=Path, default=root / 'model/V7_best.onnx')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if not 1 <= args.cameras <= 4 or not 3 <= args.iterations <= 100 or any(t < 1 or t > 12 for t in args.threads):
        parser.error('cameras must be 1..4, iterations 3..100, threads 1..12')
    configurations = []
    context = multiprocessing.get_context('spawn')
    with context.Manager() as manager:
        for threads in args.threads:
            barrier = manager.Barrier(args.cameras)
            with concurrent.futures.ProcessPoolExecutor(max_workers=args.cameras, mp_context=context) as pool:
                futures = [pool.submit(measure, str(root), str(args.model.resolve()), threads, args.provider, args.iterations, barrier)
                           for _ in range(args.cameras)]
                workers = [future.result(timeout=180) for future in futures]
            metrics = {}
            for name in ['decodeMs', 'onnxMs', 'trackingMs', 'otherPrePostprocessMs', 'inferMs', 'totalMs']:
                values = sorted(row[name] for worker in workers for row in worker['samples'])
                metrics[name] = {'median': round(statistics.median(values), 3),
                                 'p95': round(values[int((len(values) - 1) * .95)], 3),
                                 'max': round(max(values), 3)}
            configuration = {'threadsPerCamera': threads, 'cameras': args.cameras,
                             'metrics': metrics, 'workers': workers}
            configurations.append(configuration)
            print(json.dumps({'threadsPerCamera': threads, 'cameras': args.cameras, 'metrics': metrics}), flush=True)
    report = {'fixture': 'static local pool image resized to 1280x720; not live video or accuracy evaluation',
              'modelSha256': hashlib.sha256(args.model.read_bytes()).hexdigest(),
              'cpuCount': os.cpu_count(), 'requestedProvider': args.provider,
              'iterationsPerCamera': args.iterations, 'warmupsPerCamera': 3,
              'databaseWrites': False, 'configurations': configurations}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()

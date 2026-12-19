"""Record actual post-NMS measurements and replay tracker identity at source FPS."""
import argparse
import ast
import json
import os
from pathlib import Path
import sys
import subprocess
import time

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / 'backend/ai'))
os.environ.setdefault('OMP_NUM_THREADS', '2')
os.environ.setdefault('MKL_NUM_THREADS', '2')
import cv2
import numpy as np
import worker


class RecordingTracker(worker.CameraTracker):
    def update(self, results, img=None, feats=None, observed_at=None, **kwargs):
        self.measurements = results.data.tolist()
        return super().update(results, img, feats, observed_at=observed_at, **kwargs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--video', type=Path, help='Local video to analyse instead of the default MOV fixture')
    parser.add_argument('--ffmpeg-jpeg', action='store_true', help='Decode through FFmpeg MJPEG qscale=2 like the live frame pump')
    parser.add_argument('--measurements', type=Path, help='Replay a previously recorded trace without model inference')
    parser.add_argument('--fps', type=float, default=25)
    parser.add_argument('--seconds', type=float)
    parser.add_argument('--start-seconds', type=float, default=0)
    parser.add_argument('--original-tracker', action='store_true', help='Replay with the tracked Git HEAD CameraTracker')
    args = parser.parse_args()
    cv2.setNumThreads(2)
    from types import SimpleNamespace
    from ultralytics.engine.results import Boxes
    frames = []
    started = time.perf_counter()
    if args.measurements:
        if args.original_tracker:
            source = subprocess.check_output(['git', 'show', 'HEAD:backend/ai/worker.py'], cwd=ROOT, text=True)
            node = next(item for item in ast.parse(source).body if isinstance(item, ast.ClassDef) and item.name == 'CameraTracker')
            namespace = {'BYTETracker': worker.BYTETracker, 'np': np}
            exec(compile(ast.Module(body=[node], type_ignores=[]), '<original-tracker>', 'exec'), namespace)
            worker.CameraTracker = namespace['CameraTracker']
        data = json.loads(args.measurements.read_text(encoding='utf-8'))
        tracker = worker.CameraTracker(SimpleNamespace(track_high_thresh=.25, track_low_thresh=.10,
            new_track_thresh=.25, track_buffer=30, match_thresh=.8, fuse_score=True))
        height, width = data['imageShape']
        for frame in data['frames']:
            result = tracker.update(Boxes(np.asarray(frame['measurements'], dtype=np.float32).reshape(-1, 6),
                                          (height, width)).numpy(), observed_at=frame['time'])
            frames.append({**frame, 'tracks': result.tolist()})
        report = {**data, 'frames': frames}
    else:
        detector = worker.Detector(str(ROOT / 'model/V7_best.onnx'), tracker_type=RecordingTracker)
        video = args.video or next((ROOT / 'tools/camera-simulator/videos').glob('*.MOV'))
        capture = cv2.VideoCapture(str(video))
        if not capture.isOpened():
            raise RuntimeError('Cannot decode local source video')
        source_fps = capture.get(cv2.CAP_PROP_FPS)
        decoder = None
        if args.ffmpeg_jpeg:
            decoder = subprocess.Popen(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-nostdin',
                '-threads', '1', '-filter_threads', '1', '-ss', str(args.start_seconds), '-i', str(video), '-an', '-vf',
                "scale=w='min(1280,iw)':h='min(720,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
                '-fps_mode', 'passthrough', '-c:v', 'mjpeg', '-q:v', '2', '-threads', '1', '-f', 'image2pipe', 'pipe:1'],
                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
            jpeg_buffer = bytearray()
        frame_number, next_sample = 0, 0
        if args.start_seconds:
            frame_number = round(args.start_seconds * source_fps)
            next_sample = frame_number / source_fps
            capture.set(cv2.CAP_PROP_POS_FRAMES, frame_number)
        image_shape = None
        try:
            while True:
                if decoder is not None:
                    while b'\xff\xd9' not in jpeg_buffer:
                        chunk = decoder.stdout.read(16384)
                        if not chunk:
                            break
                        jpeg_buffer.extend(chunk)
                    end = jpeg_buffer.find(b'\xff\xd9')
                    if end < 0:
                        break
                    jpeg_bytes = bytes(jpeg_buffer[:end + 2])
                    del jpeg_buffer[:end + 2]
                    image = cv2.imdecode(np.frombuffer(jpeg_bytes, np.uint8), cv2.IMREAD_COLOR)
                    ok = image is not None
                else:
                    ok, image = capture.read()
                if not ok:
                    break
                timestamp = frame_number / source_fps
                frame_number += 1
                if args.seconds is not None and timestamp > args.seconds:
                    break
                if timestamp + 1e-6 < next_sample:
                    continue
                next_sample += 1 / args.fps
                if decoder is None:
                    h, w = image.shape[:2]
                    scale = min(1280 / w, 720 / h, 1)
                    image = cv2.resize(image, (round(w * scale), round(h * scale)))
                    ok, jpeg = cv2.imencode('.jpg', image, [cv2.IMWRITE_JPEG_QUALITY, 90])
                    if not ok:
                        raise RuntimeError('JPEG encode failed')
                    image = cv2.imdecode(jpeg, cv2.IMREAD_COLOR)
                image_shape = list(image.shape[:2])
                detector.infer(image, 'replay', timestamp)
                tracker = detector.trackers['replay']
                frames.append({'time': timestamp, 'measurements': tracker.measurements,
                               'tracks': tracker._format_output().tolist()})
                if len(frames) % 250 == 0:
                    args.output.parent.mkdir(parents=True, exist_ok=True)
                    args.output.write_text(json.dumps({'video': video.name, 'sampleFps': args.fps,
                        'imageShape': image_shape, 'frames': frames, 'complete': False}, separators=(',', ':')), encoding='utf-8')
                    print(json.dumps({'recordedFrames': len(frames), 'sourceTime': timestamp}), flush=True)
        finally:
            capture.release()
            if decoder is not None:
                decoder.kill()
                decoder.communicate()
        report = {'video': video.name, 'sampleFps': args.fps, 'imageShape': image_shape,
                  'providers': detector.session.get_providers(), 'frames': frames}
    ids = {int(track[4]) for frame in frames for track in frame['tracks']}
    report['summary'] = {'frames': len(frames), 'uniqueTrackIds': len(ids),
                         'tracker': 'Git HEAD' if args.original_tracker else 'working tree',
                         'elapsedSeconds': round(time.perf_counter() - started, 2),
                         'scope': 'Unlabelled video identity trace; not detection accuracy.'}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, separators=(',', ':')) + '\n', encoding='utf-8')
    print(json.dumps(report['summary']), flush=True)


if __name__ == '__main__':
    main()

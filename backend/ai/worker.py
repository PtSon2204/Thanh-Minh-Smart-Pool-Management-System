"""Private AI process: JSON headers and optional length-delimited JPEG bodies.

Risk classification belongs to the shared .NET RiskDecisionEngine. This process
only detects, tracks and renders; stdout is reserved for the worker protocol.
"""
import os
import sys
from pathlib import Path

# Bootstrap before native imports so their thread pools respect the process budget.
os.environ.setdefault("OMP_NUM_THREADS", "1")
os.environ.setdefault("MKL_NUM_THREADS", "1")
os.environ.setdefault("YOLO_AUTOINSTALL", "false")
sys.path.insert(0, str(Path(__file__).parent / ".deps"))

import contextlib
import json

import cv2
import numpy as np
import onnxruntime as ort

from detection import Detector
from tracking import CameraTracker, BYTETracker  # Public compatibility for diagnostic tools.
from worker_protocol import WorkerReply, WorkerSession, read_exact


def main(protocol):
    cv2.setNumThreads(max(1, int(os.environ.get("OMP_NUM_THREADS", "1"))))
    detector = Detector(sys.argv[1])
    # Warm up once before advertising readiness to the backend.
    detector.session.run(None, {detector.session.get_inputs()[0].name:
                               np.zeros((1, 3, detector.size, detector.size), dtype=np.float32)})
    WorkerReply({"ready": True, "classes": detector.names,
                 "providers": detector.session.get_providers(),
                 "inferenceThreads": detector.session.get_session_options().intra_op_num_threads,
                 "onnxruntimeVersion": ort.__version__, "pythonExecutable": sys.executable,
                 "directMlDeviceId": int(os.environ.get("SAFETY_ORT_DML_DEVICE_ID", "0")),
                 "modelInputSize": detector.size}).write_to(protocol)
    session = WorkerSession(detector, sys.argv[2] if len(sys.argv) > 2 else None)
    try:
        for line in sys.stdin.buffer:
            session.handle(json.loads(line), sys.stdin.buffer).write_to(protocol)
    finally:
        session.close_video()


if __name__ == "__main__":
    protocol = sys.stdout
    try:
        # Third-party logs stay on stderr; only explicit replies use protocol stdout.
        with contextlib.redirect_stdout(sys.stderr):
            main(protocol)
    except Exception:
        WorkerReply({"error": "AI_WORKER_FAILED"}).write_to(protocol)
        sys.exit(1)

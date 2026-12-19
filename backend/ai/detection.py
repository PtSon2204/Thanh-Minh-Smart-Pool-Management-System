"""ONNX preprocessing, detection decoding and one tracker per camera key."""
import ast
import os
from pathlib import Path
from types import SimpleNamespace

import cv2
import numpy as np
import onnxruntime as ort
from ultralytics.engine.results import Boxes

from tracking import CameraTracker


MODEL_SCORE_THRESHOLD = 0.10

NMS_SCORE_THRESHOLD = 0.10

NMS_IOU_THRESHOLD = 0.30

NMS_MAX_DETECTIONS = 300

MAX_TRACKERS = 32

BYTE_TRACK_HIGH_THRESHOLD = 0.25

BYTE_TRACK_LOW_THRESHOLD = 0.10

BYTE_TRACK_NEW_TRACK_THRESHOLD = 0.25

BYTE_TRACK_BUFFER = 30

BYTE_TRACK_MATCH_THRESHOLD = 0.8


class Detector:
    def __init__(self, model_path, tracker_type=CameraTracker):
        path = Path(model_path)
        if not path.is_file() or path.suffix.lower() != ".onnx":
            raise ValueError("A local ONNX model is required")
        opts = ort.SessionOptions()
        # Backend sets the CPU fallback thread budget; LIVE is configurable. GPU is
        # preferred where available, and upload still runs in a separate process.
        threads = max(1, int(os.environ.get("OMP_NUM_THREADS", "1")))

        opts.intra_op_num_threads = threads

        opts.inter_op_num_threads = 1



        preferred = os.environ.get(
            "SAFETY_ORT_PROVIDER", "DmlExecutionProvider,CPUExecutionProvider").split(",")
        available = set(ort.get_available_providers())

        providers = [p for p in preferred if p in available] or [
            "CPUExecutionProvider"]

        if "DmlExecutionProvider" in providers:
            opts.enable_mem_pattern = False
            opts.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
        # DXGI device 0 can be the integrated GPU on a dual-GPU laptop.
        dml_device_id = int(os.environ.get("SAFETY_ORT_DML_DEVICE_ID", "0"))
        if dml_device_id < 0:
            raise ValueError("DirectML device index must be non-negative")
        provider_options = [{"device_id": str(dml_device_id)} if p == "DmlExecutionProvider" else {}
                            for p in providers]

        self.session = ort.InferenceSession(
            str(path), sess_options=opts, providers=providers, provider_options=provider_options)
        metadata = self.session.get_modelmeta().custom_metadata_map

        self.names = {int(k): str(v).lower()
                      for k, v in ast.literal_eval(metadata["names"]).items()}
        if set(self.names.values()) != {"normal", "drowning"}:
            raise ValueError("Model classes must be normal and drowning")
        shape = self.session.get_inputs()[0].shape

        if len(shape) != 4 or shape[0] != 1 or shape[1] != 3 or not isinstance(shape[2], int) or shape[2] != shape[3]:
            raise ValueError(
                "Only static batch-1 square YOLO ONNX inputs are supported")
        self.size = shape[2]

        self.trackers = {}
        self.tracker_type = tracker_type

    def infer(self, image, key, observed_at=None):

        h, w = image.shape[:2]
        scale = min(self.size / w, self.size / h)
        nw, nh = round(w * scale), round(h * scale)

        left, top = (self.size - nw) // 2, (self.size - nh) // 2

        padded = np.full((self.size, self.size, 3), 114, dtype=np.uint8)

        padded[top:top + nh, left:left + nw] = cv2.resize(image, (nw, nh))

        tensor = padded[:, :, ::-
                        1].transpose(2, 0, 1).copy()[None].astype(np.float32) / 255.0

        output = self.session.run(
            None, {self.session.get_inputs()[0].name: tensor})[0]
        # (batch, 4 + num_classes, num_predictions)
        if output.ndim != 3 or output.shape[1] != 4 + len(self.names):
            raise ValueError("Unsupported YOLO output shape")
        rows = output[0].T

        classes = rows[:, 4:].argmax(1)
        scores = rows[np.arange(len(rows)), classes + 4]
        mask = scores >= MODEL_SCORE_THRESHOLD  # ByteTrack needs low-confidence detections too.
        rows, classes, scores = rows[mask], classes[mask], scores[mask]
        boxes = rows[:, :4].copy()
        boxes[:, 0] = (boxes[:, 0] - boxes[:, 2] / 2 - left) / scale
        boxes[:, 1] = (boxes[:, 1] - boxes[:, 3] / 2 - top) / scale
        boxes[:, 2:] /= scale

        indices = cv2.dnn.NMSBoxes(
            boxes.tolist(), scores.tolist(), NMS_SCORE_THRESHOLD, NMS_IOU_THRESHOLD, top_k=NMS_MAX_DETECTIONS)

        indices = np.asarray(indices, dtype=int).flatten()
        boxes, scores, classes = boxes[indices], scores[indices], classes[indices]

        boxes[:, 2:] += boxes[:, :2]
        boxes[:, [0, 2]] = boxes[:, [0, 2]].clip(0, w)
        boxes[:, [1, 3]] = boxes[:, [1, 3]].clip(0, h)
        data = np.column_stack((boxes, scores, classes)).astype(
            np.float32)  # xyxy + score + class
        if key not in self.trackers:
            if len(self.trackers) >= MAX_TRACKERS:
                self.trackers.pop(next(iter(self.trackers)))
            self.trackers[key] = self.tracker_type(SimpleNamespace(track_high_thresh=BYTE_TRACK_HIGH_THRESHOLD,
                                                               track_low_thresh=BYTE_TRACK_LOW_THRESHOLD,
                                                               new_track_thresh=BYTE_TRACK_NEW_TRACK_THRESHOLD,
                                                               track_buffer=BYTE_TRACK_BUFFER,
                                                               match_thresh=BYTE_TRACK_MATCH_THRESHOLD,
                                                               fuse_score=True))
        tracks = self.trackers[key].update(
            Boxes(data, (h, w)).numpy(), image, observed_at=observed_at)
        return [{"trackId": str(int(t[4])), "class": self.names[int(t[6])], "confidence": float(t[5]),
                 "box": [float(np.clip(t[0] / w, 0, 1)), float(np.clip(t[1] / h, 0, 1)),

                         float(np.clip(t[2] / w, 0, 1)), float(np.clip(t[3] / h, 0, 1))]} for t in tracks]

"""JSON/JPEG framing and the state of a single private AI worker session.

LIVE uses infer/render. The local video operations are also used by the existing
model verification tools; they share the detector but keep their own video state.
"""
import base64
from dataclasses import dataclass
import json

import cv2
import numpy as np

from rendering import draw

JPEG_MIN_BYTES = 4
JPEG_MAX_BYTES = 4 * 1024 * 1024


def read_exact(stream, length):
    if type(length) is not int or not JPEG_MIN_BYTES <= length <= JPEG_MAX_BYTES:
        raise ValueError("Invalid JPEG length")
    data = bytearray()
    while len(data) < length:
        chunk = stream.read(length - len(data))
        if not chunk:
            raise ValueError("Truncated JPEG")
        data.extend(chunk)
    return data


def encode_jpeg(image, quality):
    if image is None:
        raise ValueError("No frame captured yet")
    ok, encoded = cv2.imencode(".jpg", image, [cv2.IMWRITE_JPEG_QUALITY, quality])
    if not ok:
        raise ValueError("Snapshot encoding failed")
    return encoded.tobytes()


@dataclass
class WorkerReply:
    header: dict
    jpeg: bytes | None = None

    def write_to(self, protocol):
        protocol.write(json.dumps(self.header, allow_nan=False) + "\n")
        protocol.flush()
        if self.jpeg is not None:
            protocol.buffer.write(self.jpeg)
            protocol.buffer.flush()


class WorkerSession:
    def __init__(self, detector, font=None):
        self.detector = detector
        self.font = font
        self.image = None
        self.capture = None
        self.writer = None
        self.frame_index = 0
        self.fps = 0
        self.total = 0
        self.expected_frames = None

    def handle(self, request, input_stream):
        operation = request["op"]
        if operation == "infer":
            return self.infer(request, input_stream)
        handlers = {
            "open": self.open_video,
            "close": self.close_video,
            "next": self.next_frame,
            "reopen_render": self.reopen_render,
            "capture": self.capture_frame,
            "step": self.step,
            "render": self.render,
            "paint": self.paint,
        }
        if operation not in handlers:
            raise ValueError("Unknown operation")
        return handlers[operation](request)

    def infer(self, request, input_stream):
        if request.get("resetTracker", False):
            self.detector.trackers.pop(request["key"], None)
        encoded = (read_exact(input_stream, request["jpegLength"]) if "jpegLength" in request
                   else base64.b64decode(request["jpeg"]))
        self.image = cv2.imdecode(np.frombuffer(encoded, np.uint8), cv2.IMREAD_COLOR)
        if self.image is None:
            raise ValueError("Invalid JPEG")
        return WorkerReply({"detections": self.detector.infer(
            self.image, request["key"], request.get("observedAt"))})

    def _open_capture(self, request):
        self.capture = cv2.VideoCapture(request["input"])
        if not self.capture.isOpened():
            raise ValueError("Video decoder unavailable")
        self.fps = float(request["fps"])
        self.frame_index = 0
        self.expected_frames = request.get("frames")
        self.total = int(self.expected_frames if self.expected_frames is not None
                         else self.capture.get(cv2.CAP_PROP_FRAME_COUNT))

    def _open_writer(self, path):
        width = int(self.capture.get(cv2.CAP_PROP_FRAME_WIDTH))
        height = int(self.capture.get(cv2.CAP_PROP_FRAME_HEIGHT))
        self.writer = cv2.VideoWriter(path, cv2.VideoWriter_fourcc(*"mp4v"), self.fps, (width, height))
        if not self.writer.isOpened():
            raise ValueError("Video encoder unavailable")

    def open_video(self, request):
        self.close_video()
        self._open_capture(request)
        # Analysis does not encode a second video unless explicitly requested.
        if request.get("output"):
            self._open_writer(request["output"])
        return WorkerReply({"opened": True})

    def reopen_render(self, request):
        self._release_video()
        self._open_capture(request)
        self._open_writer(request["output"])
        return WorkerReply({"opened": True})

    def _release_video(self):
        if self.writer is not None:
            self.writer.release()
        if self.capture is not None:
            self.capture.release()

    def close_video(self, request=None):
        self._release_video()
        self.writer = self.capture = self.image = None
        self.detector.trackers.pop("upload", None)
        return WorkerReply({"closed": True})

    def _read_frame(self, verify_total=False):
        ok, self.image = self.capture.read()
        if not ok:
            expected = self.total if verify_total else self.expected_frames
            if expected is not None and self.frame_index != expected:
                raise ValueError("Video decoding ended before the final frame")
            self._release_video()
        return ok

    def _frame_progress(self):
        return {"timestamp": self.frame_index / self.fps,
                "progress": self.frame_index / max(self.total, 1)}

    def next_frame(self, request):
        if not self._read_frame():
            return WorkerReply({"done": True})
        result = self._frame_progress()
        result["detections"] = self.detector.infer(self.image, "upload", result["timestamp"])
        self.frame_index += 1
        return WorkerReply(result)

    def step(self, request):
        if not self._read_frame(verify_total=True):
            return WorkerReply({"done": True})
        result = self._frame_progress()
        self.frame_index += 1
        return WorkerReply(result)

    def capture_frame(self, request):
        jpeg = encode_jpeg(self.image, 90)
        return WorkerReply({"jpeg": base64.b64encode(jpeg).decode("ascii")})

    def _annotated_image(self, request):
        decisions = request["decisions"]
        if any(item.get("severity") in ("WARNING", "CRITICAL") for item in decisions):
            return draw(self.image, decisions, self.font)
        return self.image

    def paint(self, request):
        self.writer.write(self._annotated_image(request))
        return WorkerReply({"painted": True})

    def render(self, request):
        jpeg = encode_jpeg(self._annotated_image(request), 95)
        if request.get("binary", False):
            return WorkerReply({"jpegLength": len(jpeg)}, jpeg)
        return WorkerReply({"jpeg": base64.b64encode(jpeg).decode("ascii")})

import json
import os
os.environ.setdefault("OMP_NUM_THREADS", "1")
os.environ.setdefault("MKL_NUM_THREADS", "1")
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent / ".deps"))
import cv2
from rendering import draw

def render(source, boxes, target, font):
    image = cv2.imread(source)
    if image is None:
        raise ValueError("Invalid snapshot")
    with open(boxes, encoding="utf-8") as stream:
        decisions = json.load(stream)
    annotated = draw(image, decisions, font)
    # Publish only a complete JPEG, including when a worker retries after a crash.
    temp = target + ".tmp.jpg"
    try:
        if not cv2.imwrite(temp, annotated, [cv2.IMWRITE_JPEG_QUALITY, 90]):
            raise ValueError("Snapshot write failed")
        os.replace(temp, target)
    finally:
        if os.path.exists(temp):
            os.remove(temp)


if __name__ == "__main__":
    cv2.setNumThreads(1)
    if sys.argv[1:] == ["--serve"]:
        for line in sys.stdin:
            try:
                render(*json.loads(line))
                print('{"ok":true}', flush=True)
            except Exception:
                print('{"ok":false}', flush=True)
    else:
        try:
            render(*sys.argv[1:])
        except Exception:
            sys.exit(1)

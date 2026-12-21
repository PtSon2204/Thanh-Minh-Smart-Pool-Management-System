"""Summarize exported backend diagnostics; never infer browser visibility."""
import argparse
import collections
import datetime
import hashlib
import json
from pathlib import Path
import zipfile


def milliseconds(later, earlier):
    return (datetime.datetime.fromisoformat(later) - datetime.datetime.fromisoformat(earlier)).total_seconds() * 1000


def stats(values):
    ordered = sorted(values)
    if not ordered:
        return None
    return {name: round(ordered[int((len(ordered) - 1) * fraction)], 3)
            for name, fraction in [('p50', .5), ('p95', .95), ('max', 1)]}


def summarize(name, events):
    frames = [event for event in events if event.get('kind') == 'camera_analysis_frame']
    gaps = []
    for previous, current in zip(frames, frames[1:]):
        duration = milliseconds(current['capturedAt'], previous['capturedAt'])
        if duration >= 500:
            gaps.append({'from': previous['capturedAt'], 'to': current['capturedAt'],
                         'milliseconds': round(duration, 3),
                         'sessionChanged': (previous.get('cameraSession'), previous.get('workerSession')) !=
                                           (current.get('cameraSession'), current.get('workerSession'))})
    return {'file': name, 'eventCounts': dict(collections.Counter(e.get('kind') for e in events)),
            'firstEventAt': events[0].get('at') if events else None,
            'lastEventAt': events[-1].get('at') if events else None,
            'sampledFrames': len(frames),
            'activeRiskFrames': sum(bool(f.get('activeRiskTrackIds')) for f in frames),
            'activeRiskWithoutRenderedBox': sum(bool(f.get('activeRiskTrackIds')) and not f.get('renderedRiskBoxes') for f in frames),
            'sessions': len({(f.get('cameraSession'), f.get('workerSession')) for f in frames}),
            'inferenceMs': stats([f['inferenceMilliseconds'] for f in frames if f.get('inferenceMilliseconds') is not None]),
            'analysisAgeMs': stats([milliseconds(f['at'], f['capturedAt']) for f in frames]),
            'sampledFrameGapMs': stats([milliseconds(b['capturedAt'], a['capturedAt']) for a, b in zip(frames, frames[1:])]),
            'sampledGapsAtLeast500Ms': gaps}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', type=Path, help='Backend JSON array or ZIP containing JSON arrays')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if zipfile.is_zipfile(args.input):
        with zipfile.ZipFile(args.input) as archive:
            results = [summarize(name, json.loads(archive.read(name)))
                       for name in archive.namelist() if name.endswith('.json')]
    else:
        results = [summarize(args.input.name, json.loads(args.input.read_text(encoding='utf-8-sig')))]
    report = {'source': args.input.name, 'sha256': hashlib.sha256(args.input.read_bytes()).hexdigest(),
              'limitations': ['Backend frame events are sampled; short gaps may be missed.',
                              'Backend rendered boxes do not prove browser visibility.',
                              'Sampled frame gaps are not inference FPS or proof of a camera outage.',
                              'Historical exports do not establish the cause in a current session.'],
              'cameras': results}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(f'Report written: {args.output}')


if __name__ == '__main__':
    main()

import test from 'node:test';
import assert from 'node:assert/strict';
import {
  MAX_EVIDENCE_BYTES,
  MAX_EVIDENCE_PHOTOS,
  mergeEvidenceUrls,
  requiresWaterQualityEvidence,
  validateEvidenceFiles,
} from './waterQualityEvidence.js';

test('requiresWaterQualityEvidence only requires photo proof for Cleaning tasks', () => {
  assert.equal(requiresWaterQualityEvidence('Cleaning'), true);
  assert.equal(requiresWaterQualityEvidence('WaterQuality'), false);
  assert.equal(requiresWaterQualityEvidence(null), false);
});

test('validateEvidenceFiles accepts valid JPG/PNG/WEBP within 10MB and rejects invalid files', () => {
  const valid = [
    { name: 'pool-after.jpg', type: 'image/jpeg', size: 1024 },
    { name: 'chlorine.PNG', type: 'image/png', size: 2048 },
    { name: 'camera.webp', type: '', size: 4096 },
  ];
  assert.deepEqual(validateEvidenceFiles(valid), []);

  const invalid = [
    { name: 'script.txt', type: 'text/plain', size: 100 },
    { name: 'noext', type: 'image/jpeg', size: 100 },
    { name: 'empty.jpg', type: 'image/jpeg', size: 0 },
    { name: 'huge.png', type: 'image/png', size: MAX_EVIDENCE_BYTES + 1 },
  ];
  assert.equal(validateEvidenceFiles(invalid).length, 4);
});

test('mergeEvidenceUrls deduplicates URLs and caps at MAX_EVIDENCE_PHOTOS', () => {
  const existing = ['https://res.cloudinary.com/demo/1.jpg', 'https://res.cloudinary.com/demo/2.jpg'];
  const incoming = [
    ' https://res.cloudinary.com/demo/2.jpg ',
    'https://res.cloudinary.com/demo/3.jpg',
    'https://res.cloudinary.com/demo/4.jpg',
    'https://res.cloudinary.com/demo/5.jpg',
    'https://res.cloudinary.com/demo/6.jpg',
  ];

  const merged = mergeEvidenceUrls(existing, incoming);
  assert.equal(merged.length, MAX_EVIDENCE_PHOTOS);
  assert.deepEqual(merged, [
    'https://res.cloudinary.com/demo/1.jpg',
    'https://res.cloudinary.com/demo/2.jpg',
    'https://res.cloudinary.com/demo/3.jpg',
    'https://res.cloudinary.com/demo/4.jpg',
    'https://res.cloudinary.com/demo/5.jpg',
  ]);
});

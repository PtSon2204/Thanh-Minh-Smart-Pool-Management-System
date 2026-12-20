export const MAX_EVIDENCE_PHOTOS = 5;
export const MAX_EVIDENCE_BYTES = 10 * 1024 * 1024;
export const ALLOWED_IMAGE_TYPES = ['image/jpeg', 'image/jpg', 'image/png', 'image/webp'];
export const ALLOWED_IMAGE_EXTS = ['.jpg', '.jpeg', '.png', '.webp'];

export function requiresWaterQualityEvidence(taskType) {
  return taskType === 'Cleaning';
}

export function validateEvidenceFiles(files) {
  return Array.from(files || []).filter((file) => {
    const fileName = String(file?.name || '');
    const ext = fileName.includes('.')
      ? `.${fileName.split('.').pop().toLowerCase()}`
      : '';
    const fileType = String(file?.type || '').toLowerCase();
    const validType = !fileType || ALLOWED_IMAGE_TYPES.includes(fileType);
    const size = Number(file?.size ?? 0);
    return !validType || !ALLOWED_IMAGE_EXTS.includes(ext) || size <= 0 || size > MAX_EVIDENCE_BYTES;
  });
}

export function mergeEvidenceUrls(existingUrls = [], incomingUrls = [], maxPhotos = MAX_EVIDENCE_PHOTOS) {
  const merged = [];
  const seen = new Set();

  for (const url of [...(existingUrls || []), ...(incomingUrls || [])]) {
    if (typeof url !== 'string') continue;
    const trimmed = url.trim();
    if (!trimmed || seen.has(trimmed)) continue;
    seen.add(trimmed);
    merged.push(trimmed);
    if (merged.length >= maxPhotos) break;
  }

  return merged;
}

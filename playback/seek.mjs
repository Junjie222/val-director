// Original browser contract matching actor_tracks.seek; no game or network API.
export function poseAt(track, timeMs, maxGapMs = 250) {
  if (!Number.isFinite(timeMs) || !Number.isFinite(maxGapMs) || maxGapMs <= 0) throw new Error('Invalid seek');
  let low = 0, high = track.length;
  while (low < high) { const mid = (low + high) >>> 1; if (track[mid][0] < timeMs) low = mid + 1; else high = mid; }
  const right = track[low];
  if (right && right[0] === timeMs) return {position: right.slice(2, 5), yaw: right[5], pitch: right[6], evidence: 'observed'};
  if (low === 0 || low === track.length) return null;
  const left = track[low - 1], gap = right[0] - left[0];
  if (gap > maxGapMs || right[1] <= left[1]) return null;
  const alpha = (timeMs - left[0]) / gap;
  const angle = (a, b) => ((a + (((b - a + 540) % 360) - 180) * alpha) % 360 + 360) % 360;
  return {position: left.slice(2, 5).map((a, i) => a + (right[i + 2] - a) * alpha), yaw: angle(left[5], right[5]), pitch: angle(left[6], right[6]), evidence: 'interpolated'};
}

import audioBufferToWav from 'audiobuffer-to-wav';

/**
 * Pure sample-manipulation helpers behind `sp-admin-audio-editor` — no Angular/DOM dependency, so
 * they're independently testable and could be reused outside the component (e.g. a future
 * server-side or CLI editing path) without dragging Angular along.
 *
 * Every op here is non-destructive: it returns a brand-new `AudioBuffer`, leaving the one passed
 * in untouched — the component keeps the original + a history stack of these results for undo.
 */

let sharedAudioContext: AudioContext | null = null;

/** One shared context for decode + buffer construction — cheap to reuse, and browsers cap how
 *  many can exist at once (Safari in particular throws past a small handful). */
export function getAudioContext(): AudioContext {
  if (!sharedAudioContext) {
    const Ctor = window.AudioContext
      ?? (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
    sharedAudioContext = new Ctor();
  }
  return sharedAudioContext;
}

/** decodeAudioData detaches/consumes the ArrayBuffer in some browsers — always hand it a copy. */
export async function decodeAudioFile(data: ArrayBuffer): Promise<AudioBuffer> {
  return getAudioContext().decodeAudioData(data.slice(0));
}

function cloneBuffer(buffer: AudioBuffer): AudioBuffer {
  const ctx = getAudioContext();
  const clone = ctx.createBuffer(buffer.numberOfChannels, buffer.length, buffer.sampleRate);
  for (let ch = 0; ch < buffer.numberOfChannels; ch++) {
    clone.copyToChannel(buffer.getChannelData(ch).slice(), ch);
  }
  return clone;
}

function toSampleRange(buffer: AudioBuffer, startSec: number, endSec: number): { start: number; end: number } {
  const start = Math.max(0, Math.min(buffer.duration, startSec));
  const end = Math.max(start, Math.min(buffer.duration, endSec));
  return { start: Math.floor(start * buffer.sampleRate), end: Math.floor(end * buffer.sampleRate) };
}

/** Keeps only [startSec, endSec] — "trim to selection". */
export function trimBuffer(buffer: AudioBuffer, startSec: number, endSec: number): AudioBuffer {
  const { start, end } = toSampleRange(buffer, startSec, endSec);
  const length = Math.max(1, end - start);
  const ctx = getAudioContext();
  const out = ctx.createBuffer(buffer.numberOfChannels, length, buffer.sampleRate);
  for (let ch = 0; ch < buffer.numberOfChannels; ch++) {
    out.copyToChannel(buffer.getChannelData(ch).subarray(start, start + length).slice(), ch);
  }
  return out;
}

/** Removes [startSec, endSec] and splices the remaining audio together — "delete selection". */
export function cutOutBuffer(buffer: AudioBuffer, startSec: number, endSec: number): AudioBuffer {
  const { start, end } = toSampleRange(buffer, startSec, endSec);
  const removed = end - start;
  const length = Math.max(1, buffer.length - removed);
  const ctx = getAudioContext();
  const out = ctx.createBuffer(buffer.numberOfChannels, length, buffer.sampleRate);
  for (let ch = 0; ch < buffer.numberOfChannels; ch++) {
    const src = buffer.getChannelData(ch);
    const dst = new Float32Array(length);
    dst.set(src.subarray(0, start), 0);
    dst.set(src.subarray(end), start);
    out.copyToChannel(dst, ch);
  }
  return out;
}

/** Linear ramp from/to silence over `durationSec`, applied to the start ('in') or end ('out') of
 *  the whole buffer. */
export function applyFade(buffer: AudioBuffer, direction: 'in' | 'out', durationSec: number): AudioBuffer {
  const out = cloneBuffer(buffer);
  const fadeSamples = Math.max(1, Math.min(out.length, Math.floor(durationSec * out.sampleRate)));
  for (let ch = 0; ch < out.numberOfChannels; ch++) {
    const data = out.getChannelData(ch);
    if (direction === 'in') {
      for (let i = 0; i < fadeSamples; i++) data[i] *= i / fadeSamples;
    } else {
      for (let i = 0; i < fadeSamples; i++) data[out.length - fadeSamples + i] *= 1 - i / fadeSamples;
    }
  }
  return out;
}

/** Multiplies every sample by `multiplier` (1 = unchanged), clamped to the valid [-1, 1] PCM
 *  range so an aggressive boost clips cleanly instead of wrapping/distorting on export. */
export function applyGain(buffer: AudioBuffer, multiplier: number): AudioBuffer {
  const out = cloneBuffer(buffer);
  for (let ch = 0; ch < out.numberOfChannels; ch++) {
    const data = out.getChannelData(ch);
    for (let i = 0; i < data.length; i++) {
      data[i] = Math.max(-1, Math.min(1, data[i] * multiplier));
    }
  }
  return out;
}

/** Encodes to a 16-bit PCM WAV Blob — the format every replace-file/generate path already accepts
 *  for Audio assets. */
export function bufferToWavBlob(buffer: AudioBuffer): Blob {
  return new Blob([audioBufferToWav(buffer)], { type: 'audio/wav' });
}

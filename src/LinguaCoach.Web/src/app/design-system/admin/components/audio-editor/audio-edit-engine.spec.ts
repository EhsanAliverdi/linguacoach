import { applyFade, applyGain, bufferToWavBlob, cutOutBuffer, getAudioContext, trimBuffer } from './audio-edit-engine';

/** Builds a 1-second mono buffer of constant amplitude 1.0 at the given sample rate — easy to
 *  reason about exactly (e.g. "the first N samples" == "the first N/sampleRate seconds"). */
function makeConstantBuffer(seconds: number, sampleRate = 8000): AudioBuffer {
  const ctx = getAudioContext();
  const buffer = ctx.createBuffer(1, Math.round(seconds * sampleRate), sampleRate);
  buffer.getChannelData(0).fill(1);
  return buffer;
}

describe('audio-edit-engine', () => {
  it('trimBuffer keeps only the selected range', () => {
    const buffer = makeConstantBuffer(2);
    const out = trimBuffer(buffer, 0.5, 1.0);
    expect(out.duration).toBeCloseTo(0.5, 2);
    expect(out.length).toBe(4000);
  });

  it('cutOutBuffer removes the selected range and shortens the total length', () => {
    const buffer = makeConstantBuffer(2);
    const out = cutOutBuffer(buffer, 0.5, 1.0);
    expect(out.length).toBe(buffer.length - 4000);
    expect(out.duration).toBeCloseTo(1.5, 2);
  });

  it('cutOutBuffer splices the remaining audio together with no gap', () => {
    const ctx = getAudioContext();
    const buffer = ctx.createBuffer(1, 8000, 8000); // 1s @ 8kHz
    const data = buffer.getChannelData(0);
    data.fill(1, 0, 4000);   // first half = 1
    data.fill(-1, 4000);     // second half = -1
    const out = cutOutBuffer(buffer, 0.25, 0.75); // remove samples [2000, 6000)
    const outData = out.getChannelData(0);
    expect(out.length).toBe(4000);
    expect(outData[1999]).toBe(1);   // last kept sample before the cut
    expect(outData[2000]).toBe(-1);  // first kept sample after the cut, spliced with no gap
  });

  it('applyFade("in") ramps the start from silence up to full amplitude', () => {
    const buffer = makeConstantBuffer(1);
    const out = applyFade(buffer, 'in', 0.25); // 2000 samples @ 8kHz
    const data = out.getChannelData(0);
    expect(data[0]).toBeCloseTo(0, 5);
    expect(data[1999]).toBeGreaterThan(0.9);
    expect(data[5000]).toBeCloseTo(1, 5); // past the fade window, untouched
  });

  it('applyFade("out") ramps the end down to silence', () => {
    const buffer = makeConstantBuffer(1);
    const out = applyFade(buffer, 'out', 0.25);
    const data = out.getChannelData(0);
    expect(data[out.length - 1]).toBeCloseTo(0, 3);
    expect(data[0]).toBeCloseTo(1, 5); // untouched
  });

  it('applyFade does not mutate the buffer passed in', () => {
    const buffer = makeConstantBuffer(1);
    applyFade(buffer, 'in', 0.25);
    expect(buffer.getChannelData(0)[0]).toBe(1);
  });

  it('applyGain scales every sample and clamps to the valid PCM range', () => {
    const buffer = makeConstantBuffer(0.1);
    const halved = applyGain(buffer, 0.5);
    expect(halved.getChannelData(0)[0]).toBeCloseTo(0.5, 5);

    const boosted = applyGain(buffer, 3);
    expect(boosted.getChannelData(0)[0]).toBe(1); // clamped, not 3
  });

  it('bufferToWavBlob produces a non-empty audio/wav Blob', () => {
    const buffer = makeConstantBuffer(0.1);
    const blob = bufferToWavBlob(buffer);
    expect(blob.type).toBe('audio/wav');
    expect(blob.size).toBeGreaterThan(44); // bigger than just a WAV header
  });
});

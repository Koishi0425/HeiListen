// Test-only monitor. Compare before/after samples on the render thread, where
// a delayed UI callback cannot drop a block and corrupt the reference clock.
class StereoMeter extends AudioWorkletProcessor {
  constructor() {
    super();
    this.ring = [new Float32Array(sampleRate), new Float32Array(sampleRate)];
    this.steps = [600, 350, 0, 600];
    this.position = this.stable = this.elapsed = 0;
  }

  process([channels]) {
    if (!this.steps.length) return false;
    if (channels.length !== 4) return true;
    const expected = this.steps[0];
    const frames = Math.round(expected * sampleRate / 1000);
    const length = channels[0].length;
    let good = this.position >= frames;
    for (let c = 0; c < 2; c++) {
      const input = channels[c], output = channels[c + 2], ring = this.ring[c];
      let energy = 0, error = 0;
      for (let i = 0; i < length; ++i) {
        const pos = (this.position + i) % sampleRate;
        ring[pos] = input[i];
        const predicted = ring[(pos + sampleRate - frames) % sampleRate];
        energy += predicted ** 2;
        error += (output[i] - predicted) ** 2;
      }
      if (energy < length / 1024 || error > energy * .001) good = false;
    }
    this.position += length;
    this.elapsed += length;
    this.stable = good ? this.stable + length : 0;
    if (this.stable >= 4096) {
      this.port.postMessage('STEREO ' + this.steps.shift());
      this.stable = this.elapsed = 0;
    } else if (this.elapsed > sampleRate * 8) {
      this.port.postMessage('FAIL stereo mismatch at ' + expected + ' ms, rate ' + sampleRate);
      return false;
    }
    return true;
  }
}
registerProcessor('stereo-meter', StereoMeter);

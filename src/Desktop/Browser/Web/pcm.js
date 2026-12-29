// A silent output keeps the Web Audio graph pulling. The shared tab itself
// continues playback. Web Audio resamples and downmixes at the node input.
class Mono16k extends AudioWorkletProcessor {
  constructor() {
    super();
    this.block = new Int16Array(640);
    this.offset = 0;
  }
  process(inputs) {
    const channel = inputs[0][0];
    if (channel) {
      for (let i = 0; i < channel.length; ++i) {
        this.block[this.offset++] = Math.min(32767, Math.max(-32768, channel[i] * 32768));
        if (this.offset === this.block.length) {
          this.port.postMessage(this.block.buffer, [this.block.buffer]);
          this.block = new Int16Array(640);
          this.offset = 0;
        }
      }
    }
    return true;
  }
}
registerProcessor('mono-16k', Mono16k);

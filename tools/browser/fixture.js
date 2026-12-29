// Only compiled into BrowserCheck. Replace the picker with a generated stereo
// MediaStream. The isolated, muted test browser never captures a user device.
'use strict';
(() => {
  const mode = new URL(location.href).searchParams.get('test');
  // Chromium does not consistently forward console logs to stderr. Send
  // test-only markers as reserved frames over the same loopback connection.
  const send = WebSocket.prototype.send;
  let opened;
  const pending = [];
  function report(message) {
    if (!opened) { pending.push(message); return; }
    const data = new Uint8Array(1280);
    data.set(new TextEncoder().encode('HEITING-TEST ' + message).slice(0, 1279));
    send.call(opened, data);
  }
  WebSocket.prototype.send = function (payload) {
    send.call(this, payload);
    if (typeof payload === 'string' && payload.startsWith('start')) {
      opened = this;
      pending.splice(0).forEach(report);
    }
  };
  const fail = message => report('FAIL ' + message);
  const originalConnect = AudioNode.prototype.connect;
  const connect = (node, ...args) => originalConnect.call(node, ...args);
  const playback = new Map();
  let selected = false, fixtureCtx;
  window.addEventListener('error', e => fail(e.message));
  window.addEventListener('unhandledrejection', e => fail(e.reason));

  // Observe the reference stereo input and both mixed output channels at the
  // same sample clock. The test-only four-channel analyser emits only silence.
  function probe(ctx) {
    const channels = ctx.createChannelMerger(4);
    const mix = ctx.createGain();
    function tap(node, index) {
      const splitter = ctx.createChannelSplitter(2);
      connect(node, splitter);
      connect(splitter, channels, 0, index);
      connect(splitter, channels, 1, index + 1);
    }
    tap(mix, 2);
    ctx.audioWorklet.addModule('/pcm.js').then(() => {
      const analyser = new AudioWorkletNode(ctx, 'stereo-meter', {
        channelCount: 4, channelCountMode: 'explicit', channelInterpretation: 'discrete',
        outputChannelCount: [1]
      });
      analyser.port.onmessage = e => report(e.data);
      analyser.onprocessorerror = () => fail('AudioWorklet meter failed');
      connect(channels, analyser);
      connect(analyser, ctx.destination);
    }).catch(err => fail(err.message));
    return {mix, tap};
  }

  const tapped = new WeakSet();
  AudioNode.prototype.connect = function (target, ...args) {
    const ctx = this.context;
    if (ctx !== fixtureCtx && ctx.sampleRate !== 16000) {
      if (this instanceof MediaStreamAudioSourceNode || target === ctx.destination) {
        if (!playback.has(ctx)) playback.set(ctx, probe(ctx));
        const detector = playback.get(ctx);
        if (this instanceof MediaStreamAudioSourceNode && !tapped.has(this)) {
          detector.tap(this, 0);
          tapped.add(this);
        }
        if (target === ctx.destination) {
          if (mode !== 'sync') fail('Unexpected local playback in ' + mode);
          connect(this, detector.mix);
        }
      }
    }
    return connect(this, target, ...args);
  };

  const supported = navigator.mediaDevices.getSupportedConstraints();
  report('NATIVE ' + supported.suppressLocalAudioPlayback);
  Object.defineProperty(navigator.mediaDevices, 'getSupportedConstraints', {
    value: () => ({...supported, suppressLocalAudioPlayback: mode !== 'unsupported'})
  });
  Object.defineProperty(navigator.mediaDevices, 'getDisplayMedia', {
    value: async options => {
      const request = !!options.audio?.suppressLocalAudioPlayback;
      if (request !== (mode === 'sync' || mode === 'fallback'))
        fail('Unexpected suppression request ' + request + ' for ' + mode);
      report('SUPPRESS ' + request);
      selected = true;
      fixtureCtx = new AudioContext({sampleRate: 48000});
      const dest = fixtureCtx.createMediaStreamDestination();
      // The common test tone survives the mono downmix. Independent channel
      // noise identifies the exact delayed sample and catches mono playback.
      const data = fixtureCtx.createBuffer(2, 96000, 48000);
      let seed = 1229;
      for (let c = 0; c < 2; ++c) {
        const channel = data.getChannelData(c);
        for (let i = 0; i < channel.length; ++i) {
          seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
          channel[i] = .1 * Math.sin(2 * Math.PI * 700 * i / 48000) + .2 * (seed / 4294967296 - .5);
        }
      }
      const source = fixtureCtx.createBufferSource();
      source.buffer = data;
      source.loop = true;
      source.connect(dest);
      source.start();
      const audio = dest.stream.getAudioTracks()[0];
      const original = audio.getSettings.bind(audio);
      audio.getSettings = () => ({...original(), suppressLocalAudioPlayback: request && mode === 'sync'});
      const video = {getSettings() { return {displaySurface: 'browser'}; }, stop() {}};
      return {
        getTracks: () => dest.stream.getTracks(),
        getVideoTracks: () => [video],
        getAudioTracks: () => [audio]
      };
    }
  });

  const timer = setInterval(() => {
    const button = document.getElementById('choose');
    if (!selected && !button.hidden && !button.disabled) {
      clearInterval(timer);
      button.click();
    }
  }, 50);
})();

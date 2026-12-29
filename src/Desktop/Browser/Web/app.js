'use strict';
const heading = document.querySelector('#heading');
const hint = document.querySelector('#hint');
const help = document.querySelector('#help');
const button = document.querySelector('#choose');
const playbackInfo = document.querySelector('#playback');
const key = location.hash.slice(1);
history.replaceState(null, '', '/');
let socket, stream, context, source, node, active = false, ended = false;
let playback, stereoSource, lanes, changeTimer, delayMs = 0, currentLane = 0;

function describePlayback(fallback = false) {
  playbackInfo.hidden = ended;
  playbackInfo.classList.toggle('warning', fallback);
  playbackInfo.textContent = fallback
    ? '浏览器未启用声音补偿，已保留原声。字幕仍可使用。'
    : delayMs === 0 ? '按原速播放，不额外延后声音。'
      : '只将此标签页的声音延后 ' + delayMs + ' 毫秒。可在黑听助手里边听边调。';
}

function routePlayback(audio) {
  // A second context preserves the output device rate and stereo. The 16 kHz
  // recognizer has its own input and never hears this delayed copy.
  stereoSource = playback.createMediaStreamSource(new MediaStream([audio]));
  currentLane = 0;
  lanes = [0, 1].map(i => {
    const delay = playback.createDelay(2);
    const mix = playback.createGain();
    delay.delayTime.value = i === 0 ? delayMs / 1000 : 0;
    mix.gain.value = i === 0 ? 1 : 0;
    stereoSource.connect(delay).connect(mix).connect(playback.destination);
    return { delay, mix };
  });
}

function adjustPlayback() {
  // Move the silent tap, then crossfade. Sweeping the audible DelayNode
  // directly would change the speaker's pitch while the slider moves.
  clearTimeout(changeTimer);
  changeTimer = setTimeout(() => {
    if (!lanes) return;
    const old = lanes[currentLane], next = lanes[1 - currentLane];
    const time = playback.currentTime;
    next.delay.delayTime.setValueAtTime(delayMs / 1000, time);
    const start = time + 0.01;
    old.mix.gain.setValueAtTime(1, start);
    next.mix.gain.setValueAtTime(0, start);
    old.mix.gain.linearRampToValueAtTime(0, start + 0.025);
    next.mix.gain.linearRampToValueAtTime(1, start + 0.025);
    currentLane = 1 - currentLane;
  }, 100);
}

function releasePlayback() {
  clearTimeout(changeTimer);
  stereoSource?.disconnect();
  for (const lane of lanes ?? []) {
    lane.delay.disconnect();
    lane.mix.disconnect();
  }
  playback?.close().catch(() => {});
  playback = lanes = stereoSource = undefined;
}

function release() {
  releasePlayback();
  stream?.getTracks().forEach(track => track.stop());
  if (node) node.port.onmessage = null;
  node?.disconnect();
  source?.disconnect();
  context?.close().catch(() => {});
  node = source = context = stream = undefined;
}

function finish(message = '已停止共享') {
  if (ended) return;
  ended = true;
  release();
  socket?.close();
  document.body.classList.remove('live');
  playbackInfo.hidden = true;
  heading.textContent = document.title = message;
  hint.textContent = '要继续转写，请在黑听助手里重新选择标签页。';
  button.hidden = true;
  help.textContent = '现在可以关闭此页。';
}

async function choose() {
  if (active) return finish();
  button.disabled = true;
  button.textContent = '等待选择…';
  try {
    // Start Web Audio inside the button gesture, before waiting for the picker.
    context = new AudioContext({sampleRate: 16000, latencyHint: 'interactive'});
    const wantsSync = delayMs > 0;
    const canSync = wantsSync && navigator.mediaDevices.getSupportedConstraints().suppressLocalAudioPlayback === true;
    if (canSync) playback = new AudioContext({latencyHint: 'interactive'});
    const running = Promise.all([context.resume(), playback?.resume()]).catch(() => {});
    const result = await navigator.mediaDevices.getDisplayMedia({
      video: { displaySurface: 'browser', frameRate: { ideal: 1 } },
      audio: { suppressLocalAudioPlayback: canSync, echoCancellation: false, noiseSuppression: false, autoGainControl: false },
      monitorTypeSurfaces: 'exclude', systemAudio: 'exclude',
      selfBrowserSurface: 'exclude', surfaceSwitching: 'exclude'
    });
    stream = result;
    if (ended) return release();
    const surface = stream.getVideoTracks()[0]?.getSettings().displaySurface;
    stream.getVideoTracks().forEach(track => track.stop());
    if (surface !== 'browser') throw Error('请选择「标签页」中的直播或视频，以免混入其他声音。');
    const audio = stream.getAudioTracks()[0];
    if (!audio || audio.readyState === 'ended') throw Error('没有获取到音频，请勾选「共享标签页音频」后重试。');
    audio.onended = () => finish();
    await context.audioWorklet.addModule('/pcm.js');
    await Promise.race([running, new Promise(resolve => setTimeout(resolve, 3000))]);
    if (ended) return;
    if (context.state !== 'running') throw Error('浏览器未启动音频处理。请保持此页在前台，重新选择一次。');
    if (context.sampleRate !== 16000) throw Error('浏览器无法按 16 kHz 处理声音，请换用新版 Edge 或 Chrome。');
    if (audio.readyState !== 'live') throw Error('共享已结束，请重新选择标签页。');
    const suppressed = canSync && audio.getSettings().suppressLocalAudioPlayback === true;
    if (suppressed) {
      if (playback.state !== 'running') throw Error('无法播放延后的声音，请重试或将声音延后调到 0 毫秒。');
      routePlayback(audio);
    } else {
      // No second copy if the browser kept the original audible.
      releasePlayback();
    }
    describePlayback(wantsSync && !suppressed);
    node = new AudioWorkletNode(context, 'mono-16k', {channelCount: 1, channelCountMode: 'explicit', outputChannelCount: [1]});
    source = context.createMediaStreamSource(new MediaStream([audio]));
    node.port.onmessage = event => {
      if (socket.readyState === WebSocket.OPEN && socket.bufferedAmount < 16000) socket.send(event.data);
    };
    node.onprocessorerror = () => finish('音频处理意外中断');
    source.connect(node).connect(context.destination);
    socket.send(suppressed ? 'start:sync' : wantsSync ? 'start:fallback' : 'start');
    active = true;
    document.body.classList.add('live');
    heading.textContent = document.title = '正在共享标签页音频';
    hint.textContent = '现在可以切回工作或游戏窗口。有说话声时，黑听助手会在屏幕下方显示字幕。';
    help.textContent = '保留此页即可。关闭此页也会停止共享。';
    button.textContent = '停止共享';
  } catch (e) {
    release();
    if (ended) return;
    hint.textContent = e.name === 'NotAllowedError' || e.name === 'AbortError'
      ? '尚未共享。请选中标签页，勾选「共享标签页音频」并确认。'
      : e.message || '无法获取标签页音频，请再试一次。';
    button.textContent = '重新选择';
  } finally {
    button.disabled = false;
  }
}

if (!/^[0-9A-F]{48}$/.test(key) || !navigator.mediaDevices?.getDisplayMedia) {
  finish('请从黑听助手打开此页');
} else {
  socket = new WebSocket('ws://' + location.host + '/audio', 'ht.' + key);
  socket.onmessage = event => {
    const match = /^delay:(\d{1,4})$/.exec(event.data);
    if (!match || +match[1] > 1500 || ended) return;
    delayMs = Number(match[1]);
    if (lanes) adjustPlayback();
    if (!active || lanes) describePlayback();
    if (!button.onclick) {
      button.textContent = '选择标签页';
      button.disabled = false;
      button.onclick = choose;
    }
  };
  socket.onclose = () => finish(active ? '已停止共享' : '本次连接已结束');
  addEventListener('pagehide', () => finish());
}

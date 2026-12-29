const loginView = document.getElementById("loginView");
const consoleView = document.getElementById("consoleView");
const loginForm = document.getElementById("loginForm");
const loginError = document.getElementById("loginError");
const passwordInput = document.getElementById("passwordInput");
const screenImage = document.getElementById("screenImage");
const screenWrap = document.getElementById("screenWrap");
const cameraPane = document.getElementById("cameraPane");
const cameraImage = document.getElementById("cameraImage");
const cameraButton = document.getElementById("cameraButton");
const reconnectButton = document.getElementById("reconnectButton");
const logoutButton = document.getElementById("logoutButton");
const statusText = document.getElementById("statusText");

let inputSocket = null;
let audioSocket = null;
let audioContext = null;
let audioNextTime = 0;
let audioSampleRate = 16000;
let cameraOn = false;
let statusTimer = null;

loginForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  loginError.hidden = true;
  const response = await fetch("/api/login", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ password: passwordInput.value })
  });
  const data = await response.json().catch(() => ({ ok: false, message: "登录失败" }));
  if (!response.ok || !data.ok) {
    loginError.textContent = data.message || "登录失败";
    loginError.hidden = false;
    return;
  }
  enterConsole();
});

cameraButton.addEventListener("click", async () => {
  if (cameraOn) {
    await fetch("/api/camera/stop", { method: "POST" });
    setCamera(false);
    return;
  }

  await ensureAudioContext();
  const response = await fetch("/api/camera/start", { method: "POST" });
  const data = await response.json().catch(() => ({ ok: false, message: "无法打开摄像头" }));
  if (!response.ok || !data.ok) {
    alert(data.message || "无法打开摄像头");
    return;
  }
  if (data.sampleRate) {
    audioSampleRate = data.sampleRate;
  }
  setCamera(true);
  if (data.micOk === false) {
    alert(data.micMessage || "摄像头已打开，但麦克风未能打开。");
  }
});

reconnectButton.addEventListener("click", () => {
  connectStreams();
  connectInput();
  if (cameraOn) {
    connectAudio();
  }
});

logoutButton.addEventListener("click", async () => {
  await shutdownCamera();
  await fetch("/api/logout", { method: "POST" });
  leaveConsole();
});

async function boot() {
  const response = await fetch("/api/status");
  if (response.ok) {
    enterConsole();
  }
}

function enterConsole() {
  loginView.hidden = true;
  consoleView.hidden = false;
  connectStreams();
  connectInput();
  screenWrap.focus();
  statusTimer = setInterval(refreshStatus, 1500);
  refreshStatus();
}

function leaveConsole() {
  loginView.hidden = false;
  consoleView.hidden = true;
  screenImage.removeAttribute("src");
  cameraImage.removeAttribute("src");
  stopAudio();
  if (inputSocket) {
    inputSocket.close();
    inputSocket = null;
  }
  if (statusTimer) {
    clearInterval(statusTimer);
    statusTimer = null;
  }
  setCamera(false);
}

function connectStreams() {
  const stamp = Date.now();
  screenImage.src = `/stream/screen?t=${stamp}`;
  if (cameraOn) {
    cameraImage.src = `/stream/camera?t=${stamp}`;
  }
}

function connectInput() {
  if (inputSocket) {
    inputSocket.close();
  }
  const protocol = location.protocol === "https:" ? "wss" : "ws";
  inputSocket = new WebSocket(`${protocol}://${location.host}/ws/input`);
}

function setCamera(on) {
  cameraOn = on;
  cameraPane.hidden = !on;
  cameraButton.textContent = on ? "关闭摄像头和麦克风" : "打开摄像头和麦克风";
  if (on) {
    cameraImage.src = `/stream/camera?t=${Date.now()}`;
    connectAudio();
  } else {
    cameraImage.removeAttribute("src");
    stopAudio();
  }
}

async function ensureAudioContext() {
  if (!audioContext) {
    audioContext = new AudioContext();
  }
  if (audioContext.state === "suspended") {
    await audioContext.resume();
  }
}

function connectAudio() {
  stopAudio(false);
  const protocol = location.protocol === "https:" ? "wss" : "ws";
  audioSocket = new WebSocket(`${protocol}://${location.host}/ws/audio`);
  audioSocket.binaryType = "arraybuffer";
  audioSocket.addEventListener("message", async (event) => {
    if (typeof event.data === "string") {
      try {
        const info = JSON.parse(event.data);
        if (info.sampleRate) {
          audioSampleRate = info.sampleRate;
        }
      } catch {
        // Ignore malformed audio metadata.
      }
      return;
    }
    await playPcmChunk(event.data);
  });
}

function stopAudio(closeContext = false) {
  if (audioSocket) {
    audioSocket.close();
    audioSocket = null;
  }
  audioNextTime = 0;
  if (closeContext && audioContext) {
    audioContext.close();
    audioContext = null;
  }
}

async function playPcmChunk(buffer) {
  if (!audioContext || !buffer || buffer.byteLength < 2) {
    return;
  }
  if (audioContext.state === "suspended") {
    await audioContext.resume();
  }

  const pcm = new Int16Array(buffer);
  const audioBuffer = audioContext.createBuffer(1, pcm.length, audioSampleRate);
  const channel = audioBuffer.getChannelData(0);
  for (let i = 0; i < pcm.length; i++) {
    channel[i] = pcm[i] / 32768;
  }

  const source = audioContext.createBufferSource();
  source.buffer = audioBuffer;
  source.connect(audioContext.destination);
  const startAt = Math.max(audioNextTime, audioContext.currentTime + 0.04);
  source.start(startAt);
  audioNextTime = startAt + audioBuffer.duration;
}

async function shutdownCamera() {
  if (cameraOn) {
    await fetch("/api/camera/stop", { method: "POST" });
  }
}

async function refreshStatus() {
  const response = await fetch("/api/status");
  if (response.status === 401) {
    leaveConsole();
    return;
  }
  if (!response.ok) {
    statusText.textContent = "连接中断";
    return;
  }
  const data = await response.json();
  const control = data.allowControl ? "键鼠已启用" : "仅观看";
  const camera = data.cameraActive ? "摄像头开启" : "摄像头关闭";
  const mic = data.micActive ? "麦克风开启" : "麦克风关闭";
  statusText.textContent = `${control} · ${camera} · ${mic}`;
  if (data.micSampleRate) {
    audioSampleRate = data.micSampleRate;
  }
  if (cameraOn && !data.cameraActive) {
    setCamera(false);
  } else if (cameraOn && data.micActive && (!audioSocket || audioSocket.readyState > 1)) {
    connectAudio();
  }
}

function pointerPayload(type, event) {
  const rect = screenImage.getBoundingClientRect();
  const nx = rect.width ? (event.clientX - rect.left) / rect.width : 0;
  const ny = rect.height ? (event.clientY - rect.top) / rect.height : 0;
  return {
    type,
    nx,
    ny,
    button: event.button === 1 ? 1 : event.button === 2 ? 2 : 0
  };
}

function sendInput(payload) {
  if (inputSocket && inputSocket.readyState === WebSocket.OPEN) {
    inputSocket.send(JSON.stringify(payload));
  }
}

function touchAsPointer(event) {
  const touch = event.changedTouches[0] || event.touches[0];
  return {
    clientX: touch.clientX,
    clientY: touch.clientY,
    button: 0
  };
}

screenWrap.addEventListener("contextmenu", (event) => event.preventDefault());
screenImage.addEventListener("mousedown", (event) => {
  event.preventDefault();
  screenWrap.focus();
  sendInput(pointerPayload("mousedown", event));
});
window.addEventListener("mouseup", (event) => {
  if (!consoleView.hidden) {
    sendInput(pointerPayload("mouseup", event));
  }
});
screenImage.addEventListener("mousemove", (event) => {
  sendInput(pointerPayload("mousemove", event));
});
screenImage.addEventListener("touchstart", (event) => {
  event.preventDefault();
  screenWrap.focus();
  sendInput(pointerPayload("mousedown", touchAsPointer(event)));
}, { passive: false });
screenImage.addEventListener("touchmove", (event) => {
  event.preventDefault();
  sendInput(pointerPayload("mousemove", touchAsPointer(event)));
}, { passive: false });
screenImage.addEventListener("touchend", (event) => {
  event.preventDefault();
  sendInput(pointerPayload("mouseup", touchAsPointer(event)));
}, { passive: false });
screenImage.addEventListener("wheel", (event) => {
  event.preventDefault();
  const payload = pointerPayload("wheel", event);
  payload.deltaY = event.deltaY;
  sendInput(payload);
}, { passive: false });

window.addEventListener("keydown", (event) => {
  if (consoleView.hidden || document.activeElement === passwordInput) {
    return;
  }
  if (event.target && ["INPUT", "TEXTAREA", "BUTTON"].includes(event.target.tagName)) {
    return;
  }
  event.preventDefault();
  sendInput({ type: "keydown", code: event.code, key: event.key });
});

window.addEventListener("keyup", (event) => {
  if (consoleView.hidden || document.activeElement === passwordInput) {
    return;
  }
  if (event.target && ["INPUT", "TEXTAREA", "BUTTON"].includes(event.target.tagName)) {
    return;
  }
  event.preventDefault();
  sendInput({ type: "keyup", code: event.code, key: event.key });
});

boot();

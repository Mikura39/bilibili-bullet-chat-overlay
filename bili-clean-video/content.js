(() => {
  const captureAttribute = "data-bili-clean-fullscreen";
  let fullscreenActive = false;
  let savedDelay = 50;
  let savedAppearance = {};
  let savedPlayback = {};
  let storedSettings = Promise.resolve();

  function findMainVideo() {
    let bestVideo = null;
    let largestArea = 0;
    for (const video of document.querySelectorAll("video")) {
      if (!video.videoWidth || !video.videoHeight) continue;
      const { width, height } = video.getBoundingClientRect();
      if (getComputedStyle(video).visibility !== "visible") continue;
      const area = width * height;
      if (area <= largestArea) continue;
      largestArea = area;
      bestVideo = video;
    }
    return bestVideo;
  }

  function showStatus(text) {
    status.textContent = text;
    status.hidden = !status.textContent;
  }

  function showRules(preferences) {
    const found = preferences.siteRuleCount > 0;
    ruleStatus.textContent = found ? "已经成功读取屏蔽词" : "未找到可读取的 B 站屏蔽列表";
    ruleStatus.className = found ? "rule-status found" : "rule-status missing";
    ruleStatus.hidden = false;
  }

  function storeSetting(key, value) {
    chrome.storage.local.set({ [key]: value }).catch(() => {});
  }

  function appearanceSetting(change) {
    const { field, value } = change;
    const flags = ["on", "bold", "hideTop", "hideBottom", "hideScroll", "hideColor"];
    if (flags.includes(field) && typeof value === "boolean") return { [field]: value };
    if (field === "fixed" && typeof value === "boolean") return { hideTop: value, hideBottom: value };
    if (field === "opacity" && Number.isFinite(value) && value >= 0 && value <= 1) return { opacity: value };
    if (field === "size" && Number.isFinite(value) && value >= 0.4 && value <= 2) return { size: value };
    if (field === "speed" && Number.isFinite(value) && value >= 0.4 && value <= 2) return { speed: value };
    if (field === "font" && typeof value === "string" && value.length <= 70) return { font: value };
    return null;
  }

  function connectOverlay(video, delayMs, testMarker, preferences, baseline) {
    const port = chrome.runtime.connect({ name: "clean-video-overlay" });
    const listeners = new AbortController();
    let stopped = false;
    let waiting = !video.paused && video.readyState < 3;
    let reset = true;
    let qualityStamp = "";
    let lastQualityScan = -1000;
    function refreshQuality(force = false) {
      const now = performance.now();
      if (!force && now - lastQualityScan < 1000) return;
      lastQualityScan = now;
      const options = globalThis.biliOverlayQuality.list(video);
      const stamp = JSON.stringify(options);
      if (force || stamp !== qualityStamp) {
        qualityStamp = stamp;
        port.postMessage({ kind: "quality-options", options });
      }
    }

    function sendState() {
      if (stopped || !video.videoWidth || !video.videoHeight) return;
      port.postMessage({
        kind: "state", url: location.href, time: video.currentTime,
        duration: Number.isFinite(video.duration) ? video.duration : 0,
        rate: video.playbackRate, aspect: video.videoWidth / video.videoHeight,
        moving: !video.paused && !video.ended && !video.seeking && !waiting && video.readyState >= 3,
        delay: delayMs / 1000, marker: testMarker, reset,
        paused: video.paused || video.ended, volume: video.volume, muted: video.muted
      });
      reset = false;
      refreshQuality();
    }

    for (const name of ["play", "pause", "volumechange", "ratechange", "loadedmetadata", "ended", "resize"]) {
      video.addEventListener(name, sendState, { signal: listeners.signal });
    }
    for (const name of ["waiting", "seeking", "playing", "seeked"]) {
      video.addEventListener(name, () => {
        if (name === "waiting" || name === "seeking") waiting = true;
        if (name === "playing" || name === "seeked") waiting = video.readyState < 3;
        if (name === "seeking" || name === "seeked") reset = true;
        sendState();
      }, { signal: listeners.signal });
    }

    port.onMessage.addListener(message => {
      if (message.kind === "status") showStatus(message.text || "");
      if (message.kind !== "control" || document.fullscreenElement !== video) return;
      const value = message.value;
      if (message.action === "appearance") {
        const change = appearanceSetting(message);
        if (change) {
          savedAppearance = { ...savedAppearance, ...change };
          storeSetting("appearance", savedAppearance);
        }
        return;
      }
      if (message.action === "reset-appearance") {
        savedAppearance = {};
        storeSetting("appearance", savedAppearance);
        const original = globalThis.biliOverlayPreferences(words.value, baseline);
        showRules(original);
        port.postMessage(original);
        return;
      }
      switch (message.action) {
        case "toggle": if (video.paused) video.play().catch(() => {}); else video.pause(); break;
        case "seek":
          if (Number.isFinite(value) && Number.isFinite(video.duration)) {
            video.currentTime = Math.max(0, Math.min(video.duration, value));
          }
          break;
        case "volume":
          if (Number.isFinite(value)) {
            video.volume = Math.max(0, Math.min(1, value));
            video.muted = false;
            savedPlayback = { ...savedPlayback, volume: video.volume, muted: false };
            storeSetting("playback", savedPlayback);
          }
          break;
        case "mute":
          video.muted = !video.muted;
          savedPlayback = { ...savedPlayback, muted: video.muted };
          storeSetting("playback", savedPlayback);
          break;
        case "rate":
          if (Number.isFinite(value) && value >= 0.5 && value <= 3) {
            video.playbackRate = value;
            savedPlayback = { ...savedPlayback, rate: value };
            storeSetting("playback", savedPlayback);
          }
          break;
        case "quality-list": refreshQuality(true); return;
        case "quality":
          if (Number.isInteger(value)) globalThis.biliOverlayQuality.select(video, value);
          refreshQuality(true);
          return;
        case "exit": document.exitFullscreen().catch(() => {}); break;
      }
      sendState();
    });
    const timer = setInterval(sendState, 200);
    function stop() {
      if (stopped) return;
      stopped = true;
      clearInterval(timer);
      listeners.abort();
      port.disconnect();
    }
    port.onDisconnect.addListener(() => {
      if (!stopped) showStatus(chrome.runtime.lastError?.message || "弹幕连接已断开");
      stop();
    });
    port.postMessage(preferences);
    sendState();
    return stop;
  }

  async function showCleanFullscreen() {
    if (fullscreenActive) return;
    const video = findMainVideo();
    if (!video) {
      showStatus("请先播放视频");
      return;
    }

    const baseline = globalThis.biliSampleDanmaku(video);
    fullscreenActive = true;
    const hadControls = video.controls;
    let stopOverlay;
    let restored = false;
    const delayMs = Math.max(-2000, Math.min(2000, Number(delay.value) || 0));
    if (savedDelay !== delayMs) {
      savedDelay = delayMs;
      chrome.storage.local.set({ delayMs }).catch(() => {});
    }

    function restore() {
      if (restored) return;
      restored = true;
      fullscreenActive = false;
      document.removeEventListener("fullscreenchange", restoreAfterExit);
      video.removeAttribute(captureAttribute);
      video.controls = hadControls;
      stopOverlay?.();
    }

    function restoreAfterExit() {
      if (document.fullscreenElement !== video) restore();
    }

    showStatus("正在连接弹幕程序");
    ruleStatus.hidden = true;
    styleStatus.hidden = true;
    video.setAttribute(captureAttribute, "");
    video.controls = false;
    document.addEventListener("fullscreenchange", restoreAfterExit);
    try {
      await video.requestFullscreen({ navigationUI: "hide" });
    } catch (error) {
      restore();
      showStatus("全屏失败，请重试");
      console.warn("B 站全屏弹幕", error);
      return;
    }
    await storedSettings;
    if (!restored) {
      try {
        storeSetting("words", words.value.slice(0, 2000));
        const preferences = globalThis.biliOverlayPreferences(words.value, baseline);
        showRules(preferences);
        styleStatus.textContent = preferences.sampledStyle ? "字样来自当前 B 站弹幕" :
          preferences.profileFound ? "字样使用可读取的站内设置" : "未找到站内字样，使用插件设置";
        styleStatus.hidden = false;
        if (Number.isFinite(savedPlayback.volume) && savedPlayback.volume >= 0 && savedPlayback.volume <= 1)
          video.volume = savedPlayback.volume;
        if (typeof savedPlayback.muted === "boolean") video.muted = savedPlayback.muted;
        if (Number.isFinite(savedPlayback.rate) && savedPlayback.rate >= 0.5 && savedPlayback.rate <= 3)
          video.playbackRate = savedPlayback.rate;
        stopOverlay = connectOverlay(video, delayMs, marker.checked, { ...preferences, ...savedAppearance }, baseline);
      } catch (error) {
        showStatus("无法启动弹幕同步：" + error.message);
      }
    }
  }

  const host = document.createElement("div");
  host.style.cssText = "all:initial;position:fixed;right:16px;bottom:16px;z-index:2147483647";
  const shadow = host.attachShadow({ mode: "closed" });
  const style = document.createElement("style");
  style.textContent = `
    :host { color-scheme: dark; }
    .panel { position: relative; color: #e8edf4; font: 13px/1.4 system-ui; }
    .actions { display: flex; align-items: center; gap: 3px; padding: 3px; border-radius: 9px;
      background: #171b22; border: 1px solid #343c49; box-shadow: 0 4px 16px #05070a60; }
    .more { position: absolute; right: 0; bottom: calc(100% + 8px); box-sizing: border-box;
      width: min(300px, calc(100vw - 32px)); padding: 10px; background: #171b22;
      border: 1px solid #343c49; border-radius: 9px; box-shadow: 0 12px 32px #05070a75; }
    [hidden] { display: none !important; }
    button { color: #e8edf4; background: #252b35; border: 1px solid #434d5d;
      min-height: 26px; padding: 3px 7px; border-radius: 5px; cursor: pointer; font: 12px/1.3 system-ui; }
    button.settings-button { display: grid; place-items: center; width: 26px; padding: 0; }
    .settings-button::before { content: ""; width: 5px; height: 5px; border: solid currentColor;
      border-width: 0 1.5px 1.5px 0; transform: translateY(1px) rotate(225deg); }
    .settings-button[aria-expanded="true"]::before { transform: translateY(-1px) rotate(45deg); }
    button.primary { white-space: nowrap; color: #062131; background: #64cbe9; border-color: #64cbe9; font-weight: 650; }
    button:hover { filter: brightness(1.12); }
    button:focus-visible, input:focus-visible { outline: 2px solid #64cbe9; outline-offset: 2px; }
    .settings { display: grid; grid-template-columns: 1fr auto; gap: 7px 10px; }
    label { display: flex; align-items: center; gap: 7px; color: #c7d0dc; }
    .words { grid-column: 1 / -1; }
    input[type=number], input[type=text] { color:#e8edf4; background:#10141a; border:1px solid #3b4554;
      border-radius:5px; min-width:0; padding:4px 6px; font:inherit; }
    input[type=number] { width: 57px; }
    input[type=text] { flex: 1; }
    input[type=checkbox] { margin:0; accent-color:#64cbe9; }
    .rule-status { margin: 8px 0 0; padding: 4px 7px; border-radius: 5px; color:#fff; }
    .rule-status.found { background:#166534; }
    .rule-status.missing { background:#991b1b; }
    .status { color:#aab7c8; overflow-wrap:anywhere; margin:6px 0 0; font-size:12px; }
  `;
  const panel = document.createElement("div");
  panel.className = "panel";
  const actions = document.createElement("div");
  actions.className = "actions";
  const more = document.createElement("div");
  more.id = "bili-overlay-settings";
  more.className = "more";
  more.hidden = true;
  const settings = document.createElement("div");
  settings.className = "settings";
  const delayLabel = document.createElement("label");
  const delay = document.createElement("input");
  delay.type = "number";
  delay.min = "-2000";
  delay.max = "2000";
  delay.step = "10";
  delay.value = "50";
  delayLabel.append("弹幕延迟（ms）", delay);
  const markerLabel = document.createElement("label");
  const marker = document.createElement("input");
  marker.type = "checkbox";
  markerLabel.append(marker, "测试字");
  const wordLabel = document.createElement("label");
  wordLabel.className = "words";
  const words = document.createElement("input");
  words.type = "text";
  words.placeholder = "逗号分隔";
  words.maxLength = 2000;
  wordLabel.append("补充屏蔽词", words);
  settings.append(delayLabel, markerLabel, wordLabel);
  const status = document.createElement("p");
  status.className = "status";
  status.setAttribute("role", "status");
  status.hidden = true;
  const ruleStatus = document.createElement("p");
  ruleStatus.className = "rule-status";
  ruleStatus.setAttribute("role", "status");
  ruleStatus.hidden = true;
  const styleStatus = document.createElement("p");
  styleStatus.className = "status";
  styleStatus.hidden = true;
  storedSettings = chrome.storage.local.get(["delayMs", "words", "appearance", "playback"]).then(result => {
    savedAppearance = result.appearance ?? {};
    savedPlayback = result.playback ?? {};
    if (typeof result.words === "string") words.value = result.words;
    if (!Number.isFinite(result.delayMs)) return;
    savedDelay = result.delayMs;
    delay.value = String(savedDelay);
  }).catch(() => {});

  const fullscreenButton = document.createElement("button");
  fullscreenButton.type = "button";
  fullscreenButton.className = "primary";
  fullscreenButton.textContent = "全屏＋独立弹幕";
  fullscreenButton.addEventListener("click", () => {
    setSettingsOpen(false);
    showCleanFullscreen();
  });
  const settingsButton = document.createElement("button");
  settingsButton.type = "button";
  settingsButton.className = "settings-button";
  settingsButton.setAttribute("aria-controls", more.id);

  function setSettingsOpen(open) {
    const label = open ? "收起弹幕设置" : "展开弹幕设置";
    more.hidden = !open;
    settingsButton.setAttribute("aria-expanded", String(open));
    settingsButton.setAttribute("aria-label", label);
    settingsButton.title = label;
  }

  setSettingsOpen(false);
  settingsButton.addEventListener("click", () => setSettingsOpen(more.hidden));
  document.addEventListener("pointerdown", event => {
    if (!more.hidden && !event.composedPath().includes(host)) setSettingsOpen(false);
  }, true);
  actions.append(fullscreenButton, settingsButton);
  panel.addEventListener("click", event => event.stopPropagation());
  panel.addEventListener("keydown", event => {
    if (event.key === "Escape" && !more.hidden) {
      setSettingsOpen(false);
      settingsButton.focus();
      event.preventDefault();
    }
    event.stopPropagation();
  });
  more.append(settings, ruleStatus, styleStatus, status);
  panel.append(actions, more);
  shadow.append(style, panel);
  document.body.append(host);
})();









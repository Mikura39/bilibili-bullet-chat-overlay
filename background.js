import { decodeSegment, parseVideoPage, selectCid } from "./danmaku.js";

const apiOrigin = "https://api.bilibili.com";
const hostName = "com.bili_clean_video.danmaku";

async function request(path, query, signal) {
  const url = new URL(path, apiOrigin);
  url.search = new URLSearchParams(query);
  const response = await fetch(url, { signal, credentials: "omit", redirect: "error" });
  if (!response.ok) throw Error("B站请求失败，HTTP " + response.status);
  return response;
}

chrome.runtime.onConnect.addListener(port => {
  if (port.name !== "clean-video-overlay" || port.sender?.frameId !== 0) return;
  const sender = new URL(port.sender.url);
  if (sender.origin !== "https://www.bilibili.com") return;

  const abort = new AbortController();
  const native = chrome.runtime.connectNative(hostName);
  let nativeAlive = true;
  let disposed = false;
  let sourceKey = "";
  let source;
  let nextState;
  let pumpRunning = false;

  function report(message) {
    if (!disposed) port.postMessage({ kind: "status", ...message });
  }

  function send(message) {
    if (nativeAlive && !disposed) native.postMessage(message);
  }

  native.onDisconnect.addListener(() => {
    nativeAlive = false;
    report({ level: "error", text: chrome.runtime.lastError?.message ?? "弹幕程序已退出" });
  });
  native.onMessage.addListener(message => {
    if (disposed) return;
    if (message.kind === "control") {
      if (["toggle", "seek", "volume", "mute", "rate", "exit", "appearance", "reset-appearance", "quality", "quality-list"].includes(message.action))
        port.postMessage(message);
    } else report(message);
  });
  port.onDisconnect.addListener(() => {
    disposed = true;
    abort.abort();
    source?.abort.abort();
    if (nativeAlive) native.disconnect();
  });

  function getSource(url) {
    const location = new URL(url);
    if (location.origin !== sender.origin) throw Error("无效的视频页面");
    const key = location.pathname + "?p=" + (location.searchParams.get("p") ?? "1");
    if (key === sourceKey && source) return source;
    source?.abort.abort();
    sourceKey = key;
    const controller = new AbortController();
    const page = parseVideoPage(location);
    const current = { abort: controller, page, loaded: new Set(), retryAfter: new Map() };
    source = current;
    return current;
  }

  async function loadSegments() {
    if (pumpRunning) return;
    pumpRunning = true;
    try {
      while (nextState && nativeAlive && !disposed) {
        const state = nextState;
        nextState = null;
        const current = state.source;
        const index = Math.floor(state.time / 360) + 1;
        const offset = state.time % 360;
        const indexes = [index];
        if (index > 1 && offset < 12) indexes.push(index - 1);
        if (offset > 335 && state.duration > index * 360) indexes.push(index + 1);
        for (const segment of indexes) {
          if (source !== current || disposed || !nativeAlive) break;
          if (current.loaded.has(segment) || (current.retryAfter.get(segment) ?? 0) > Date.now()) continue;
          try {
            if (!current.cid) {
              const page = current.page;
              const signal = AbortSignal.any([current.abort.signal, AbortSignal.timeout(8000)]);
              const metadata = await request(page.route, page.query, signal);
              const cid = selectCid(page, await metadata.json());
              if (!/^\d+$/.test(String(cid))) throw Error("没找到当前视频或分集的 cid");
              current.cid = cid;
            }
            const response = await request("/x/v2/dm/web/seg.so", {
              type: 1, oid: current.cid, segment_index: segment
            }, AbortSignal.any([current.abort.signal, abort.signal, AbortSignal.timeout(8000)]));
            const items = decodeSegment(new Uint8Array(await response.arrayBuffer()));
            if (source !== current || disposed) break;
            send({ kind: "items", items, segment });
            current.loaded.add(segment);
            report({ level: "ok", text: "弹幕已加载（当前分段 " + items.length + " 条）" });
          } catch (error) {
            if (source !== current || disposed) break;
            current.retryAfter.set(segment, Date.now() + 15000);
            report({ level: "error", text: error.message });
          }
        }
      }
    } finally {
      pumpRunning = false;
    }
  }

  port.onMessage.addListener(message => {
    if (!nativeAlive) return;
    if (message.kind === "preferences" || message.kind === "quality-options") {
      send(message);
      return;
    }
    if (message.kind !== "state") return;
    if (![message.time, message.duration, message.rate, message.aspect, message.delay].every(Number.isFinite)) return;
    if (message.time < 0 || message.duration < 0 || message.rate < 0 || message.rate > 16 ||
        message.aspect < 0.1 || message.aspect > 10 || Math.abs(message.delay) > 2) return;
    try {
      const previous = source;
      const current = getSource(message.url);
      if (previous !== current) send({ kind: "reset" });
      const { time, duration, rate, aspect, delay } = message;
      send({
        kind: "state", time, rate, aspect, delay, duration,
        paused: message.paused === true, muted: message.muted === true,
        volume: Number.isFinite(message.volume) ? Math.max(0, Math.min(1, message.volume)) : 1,
        moving: message.moving === true, reset: message.reset === true,
        marker: message.marker === true
      });
      nextState = { source: current, time, duration };
      loadSegments();
    } catch (error) {
      report({ level: "error", text: error.message });
    }
  });
});



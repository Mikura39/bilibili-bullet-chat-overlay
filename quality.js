(() => {
  const selector = ".bpx-player-ctrl-quality-menu [data-value], .bilibili-player-video-quality-menu [data-value]";
  const active = ".bpx-state-active, .bui-select-item-active, .active, [aria-selected='true']";
  function entries(video) {
    const root = video.closest(".bpx-player-container, .bilibili-player-area") ?? document;
    const result = new Map();
    for (const node of root.querySelectorAll(selector)) {
      const id = Number(node.getAttribute("data-value"));
      if (!Number.isInteger(id) || id < 0 || id > 200) continue;
      const row = node.closest("li") ?? node;
      const label = row.textContent.trim().replace(/\s+/gu, " ").slice(0, 44);
      if (!label || result.has(id)) continue;
      const current = row.matches(active) || node.matches(active);
      const unavailable = row.matches("[aria-disabled='true'], .bpx-state-disabled, .disabled");
      result.set(id, {
        node,
        display: {
          id, label, current, enabled: current || !unavailable
        }
      });
    }
    return result;
  }
  globalThis.biliOverlayQuality = {
    list(video) { return [...entries(video).values()].slice(0, 20).map(item => item.display); },
    select(video, id) {
      const entry = entries(video).get(id);
      if (!entry?.display.enabled) return false;
      if (!entry.display.current) entry.node.click();
      return true;
    }
  };
})();

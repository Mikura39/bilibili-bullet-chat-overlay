(() => {
  function readJson(key) {
    try { return JSON.parse(localStorage.getItem(key)); } catch { return null; }
  }
  function ratio(value, fallback, min, max) {
    if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
    return Math.max(min, Math.min(max, value > max && value <= 200 ? value / 100 : value));
  }
  function rulesFor(list) {
    if (!Array.isArray(list)) return [];
    const result = [];
    for (const rule of list.slice(0, 500)) {
      if (!rule || rule.enabled === false || rule.enable === false || rule.s === false) continue;
      const type = rule.type ?? rule.t;
      const text = rule.filter ?? rule.value ?? rule.v;
      if (typeof text !== "string" || !text.trim() || text.length > 160) continue;
      if (type === 0 || type === "keyword" || type === "text") result.push({ type: "word", text: text.trim() });
      if (type === 1 || type === "regexp" || type === "regex") result.push({ type: "regex", text });
      if (type === 2 || type === "user") result.push({ type: "user", text: text.trim() });
    }
    return result;
  }
  globalThis.biliSampleDanmaku = function (video) {
    const root = video.closest(".bpx-player-container, #bilibili-player") ?? document;
    const layer = root.querySelector(".bpx-player-dm-wrap, .bilibili-danmaku");
    const sizes = new Map();
    for (const node of [...root.querySelectorAll(".bpx-player-dm-itm, .bilibili-danmaku .bilibili-danmaku-item")].slice(0, 24)) {
      if (node.childElementCount !== 0 || !node.textContent.trim()) continue;
      const style = getComputedStyle(node);
      const size = Number.parseFloat(style.fontSize);
      if (!(size >= 12 && size <= 65) || style.visibility === "hidden") continue;
      const key = size + "|" + style.fontFamily + "|" + style.fontWeight;
      const previous = sizes.get(key);
      sizes.set(key, { size, fontFamily: style.fontFamily, fontWeight: Number(style.fontWeight),
        count: (previous?.count ?? 0) + 1 });
    }
    const sample = [...sizes.values()].sort((a, b) => b.count - a.count)[0];
    const layerOpacity = layer ? Number(getComputedStyle(layer).opacity) : undefined;
    return { sample, layerOpacity, pixelRatio: Math.max(0.75, Math.min(4, devicePixelRatio || 1)) };
  };

  globalThis.biliOverlayPreferences = function (extraWords = "", baseline = {}) {
    const profile = readJson("bpx_player_profile") || {};
    const dm = profile.dmSetting || {};
    const block = profile.block || dm.block || {};
    const list = block.list ?? dm.blockList ?? profile.blockList;
    const rules = block.status === false || block.enabled === false ? [] : rulesFor(list);
    const siteRuleCount = rules.length;
    const direct = (name, alias) => dm[name] === false || dm[alias] === false;
    const boolean = (...names) => names.some(name => dm[name] === true);
    const rawFont = baseline.sample?.fontFamily ?? dm.fontFamily ?? dm.fontfamily;
    const siteSize = ratio(dm.fontSize ?? dm.fontsize, 1, 0.4, 2);
    const rawStroke = dm.fontBorder ?? dm.fontborder;
    const parsedArea = dm.dmArea ?? dm.dmarea ?? dm.area;
    const area = parsedArea === 0 ? 1 : ratio(parsedArea, 1, 0.1, 1);
    for (const word of extraWords.split(/[,，\n]/u).slice(0, 50)) {
      if (word.trim()) rules.push({ type: "word", text: word.trim().slice(0, 160) });
    }
    return {
      kind: "preferences",
      on: dm.dmSwitch !== false && dm.dm_switch !== false && dm.status !== false,
      opacity: ratio(dm.opacity ?? dm.fontOpacity ?? baseline.layerOpacity, 1, 0, 1),
      size: siteSize,
      basePixels: (baseline.sample ? baseline.sample.size / siteSize : 22) * (baseline.pixelRatio ?? 1),
      sampledStyle: !!baseline.sample,
      speed: ratio(dm.speedPlus ?? dm.speedplus, 1, 0.4, 2),
      area,
      font: typeof rawFont === "string" ? rawFont.replace(/["']/g, "").split(",").map(x => x.trim()).filter(Boolean).slice(0, 5).join(", ").slice(0, 160) : "",
      bold: Number.isFinite(baseline.sample?.fontWeight) ? baseline.sample.fontWeight >= 600 : dm.bold !== false,
      stroke: Number.isInteger(rawStroke) && rawStroke >= 0 && rawStroke <= 2 ? rawStroke : 0,
      speedSync: boolean("speedSync", "speedsync"),
      subtitleMargin: boolean("preventShade", "preventshade"),
      hideTop: direct("blocktop", "blockTop"), hideBottom: direct("blockbottom", "blockBottom"),
      hideScroll: direct("blockscroll", "blockScroll"), hideColor: direct("blockcolor", "blockColor"),
      rules,
      ruleSourceFound: Array.isArray(list),
      siteRuleCount,
      profileFound: !!profile.dmSetting
    };
  };
})();



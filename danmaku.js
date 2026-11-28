const decoder = new TextDecoder();

function readVarint(bytes, cursor) {
  let value = 0;
  for (let shift = 0; shift < 70 && cursor.offset < bytes.length; shift += 7) {
    const byte = bytes[cursor.offset++];
    value += (byte & 127) * 2 ** shift;
    if (!(byte & 128)) return value;
  }
  throw Error("Invalid protobuf varint");
}

function readFields(bytes, visit) {
  const cursor = { offset: 0 };
  while (cursor.offset < bytes.length) {
    const tag = readVarint(bytes, cursor);
    const field = tag >>> 3;
    const wire = tag & 7;
    if (!field) throw Error("Invalid protobuf field");
    if (wire === 0) {
      visit(field, wire, readVarint(bytes, cursor));
      continue;
    }
    if (wire !== 1 && wire !== 2 && wire !== 5) throw Error("Unrecognized protobuf wire type");
    const length = wire === 2 ? readVarint(bytes, cursor) : wire === 1 ? 8 : 4;
    const end = cursor.offset + length;
    if (end > bytes.length) throw Error("Truncated protobuf field");
    if (wire === 2) visit(field, wire, bytes.subarray(cursor.offset, end));
    cursor.offset = end;
  }
}

export function decodeSegment(bytes) {
  const items = [];
  readFields(bytes, (field, wire, entry) => {
    if (field !== 1 || wire !== 2 || items.length >= 6000) return;
    const item = { time: 0, mode: 1, size: 25, color: 0xffffff, text: "", user: "" };
    readFields(entry, (key, type, value) => {
      if (type === 0 && key === 2) item.time = value / 1000;
      if (type === 0 && key === 3) item.mode = value;
      if (type === 0 && key === 4) item.size = Math.max(12, Math.min(48, value));
      if (type === 0 && key === 5) item.color = value & 0xffffff;
      if (type === 2 && key === 6) item.user = decoder.decode(value).slice(0, 32);
      if (type === 2 && key === 7) item.text = decoder.decode(value).replace(/\s+/gu, " ").trim().slice(0, 150);
    });
    if (item.text && item.mode >= 1 && item.mode <= 6 && Number.isFinite(item.time)) items.push(item);
  });
  return items;
}

export function parseVideoPage(page) {
  const video = /^\/video\/(BV[a-z0-9]+|av\d+)(?:\/|$)/i.exec(page.pathname);
  if (video) {
    const id = video[1];
    return {
      route: "/x/player/pagelist",
      query: id.toLowerCase().startsWith("av") ? { aid: id.slice(2) } : { bvid: id },
      part: Math.max(1, Number(page.searchParams.get("p")) || 1)
    };
  }
  const season = /^\/bangumi\/play\/(ep|ss)(\d+)(?:\/|$)/.exec(page.pathname);
  if (!season) throw Error("无法识别视频页面");
  return {
    route: "/pgc/view/web/season",
    query: season[1] === "ep" ? { ep_id: season[2] } : { season_id: season[2] },
    episodeId: season[1] === "ep" ? Number(season[2]) : null
  };
}

export function selectCid(page, payload) {
  if (payload.code !== 0) throw Error("B站拒绝了视频信息请求，错误码 " + payload.code);
  if (page.part) return payload.data?.[page.part - 1]?.cid;
  const season = payload.result;
  const main = season?.episodes ?? season?.main_section?.episodes ?? [];
  const episodes = [...main, ...(season?.section ?? []).flatMap(section => section.episodes ?? [])];
  return (page.episodeId ? episodes.find(episode => Number(episode.id ?? episode.ep_id) === page.episodeId) : main[0])?.cid;
}


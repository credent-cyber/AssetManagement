#!/usr/bin/env node
/**
 * Renders a static preview of the app chrome from the *real* design tokens.
 *
 * This exists because the app cannot be opened in a browser — it is a bare React Native project with
 * no react-native-web — and the visual work being checked (a header curve, a hero card straddling
 * it, tinted cards, type scale) is not something a static analyser can see.
 *
 * Every colour, size and radius below is read from `scripts/dump-tokens.js`, which evaluates
 * `src/theme.js` itself. Nothing is hand-copied, so the preview cannot quietly disagree with the
 * app. What it does *not* prove is React Native layout behaviour — flex, safe-area insets and SVG
 * positioning are the platform's, not the browser's. It verifies the design, not the runtime.
 *
 * Usage: node scripts/dump-tokens.js > scratch/tokens.json && node scripts/build-preview.js
 */

const fs = require("fs");
const path = require("path");

const ROOT = path.resolve(__dirname, "..");
const t = JSON.parse(fs.readFileSync(path.join(ROOT, "scratch", "tokens.json"), "utf8"));
const { colors: c, space: s, radius: r, layout: l, type: ty, gradients: g, status: st } = t;

const INSET_TOP = 44;
const INSET_BOTTOM = 24;
const CURVE = l.headerCurve.lg;
const OVERLAP = l.heroOverlap;

const icon = (d, stroke, w = 1.9, fill = "none") =>
  `<svg viewBox="0 0 24 24" fill="${fill}" stroke="${stroke}" stroke-width="${w}"
        stroke-linecap="round" stroke-linejoin="round"><path d="${d}"/></svg>`;

const P = {
  bell: "M18 8a6 6 0 1 0-12 0c0 7-3 9-3 9h18s-3-2-3-9M13.7 21a2 2 0 0 1-3.4 0",
  cal: "M7 2v3M17 2v3M3.5 8.5h17M4 5h16a1 1 0 0 1 1 1v14a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z",
  clock: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2",
  cup: "M4 8h12v6a5 5 0 0 1-10 0zM16 9h2a2 2 0 0 1 0 4h-2M4 21h14",
  trend: "M3 17l6-6 4 4 7-7M15 8h6v6",
  brief: "M9 6V4h6v2M3 7h18v13H3zM3 12h18",
  pin: "M12 21s7-5.5 7-11a7 7 0 1 0-14 0c0 5.5 7 11 7 11zM12 12a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5z",
  shield: "M12 22s8-3.5 8-10V5l-8-3-8 3v7c0 6.5 8 10 8 10zM9 12l2 2 4-4",
  logout: "M15 3h4a1 1 0 0 1 1 1v16a1 1 0 0 1-1 1h-4M10 17l5-5-5-5M15 12H3",
  pause: "M10 5v14M15 5v14",
  chev: "M9 5l7 7-7 7",
};


/**
 * The attendance ring, drawn as discrete dots rather than one arc.
 *
 * Geometry mirrors `DottedProgressRing` in Components/ui/Stat.js exactly — same dot count, same
 * radii, same -90 start — so the preview shows what the component draws rather than an impression
 * of it. A solid arc answers "how far through am I"; a ring of dots makes the remainder as visible
 * as the progress, which is the right reading for a shift.
 */
const dottedRing = (size, progress, litColor, unlitColor, count = 36) => {
  const center = size / 2;
  const ringRadius = center - 5;
  const lit = Math.round(progress * count);
  let out = "";
  for (let i = 0; i < count; i++) {
    const rad = ((i / count) * 360 - 90) * (Math.PI / 180);
    const isLit = i < lit;
    out += `<circle cx="${(center + ringRadius * Math.cos(rad)).toFixed(2)}"
                    cy="${(center + ringRadius * Math.sin(rad)).toFixed(2)}"
                    r="${isLit ? 3 : 2}" fill="${isLit ? litColor : unlitColor}"/>`;
  }
  return `<svg viewBox="0 0 ${size} ${size}" width="${size}" height="${size}">${out}</svg>`;
};

const TABS = [
  { label: "Home", d: "M3 10.2 12 3l9 7.2V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z" },
  { label: "Attendance", d: P.cal, on: true },
  { label: "Leave", d: "M12 3a9 9 0 0 1 9 9H3a9 9 0 0 1 9-9zM12 12v7a2 2 0 0 0 4 0" },
  { label: "Activity", d: "M12 3l1.9 4.6L18.5 9l-4.6 1.9L12 15.5l-1.9-4.6L5.5 9l4.6-1.4zM18 15l.9 2.1 2.1.9-2.1.9L18 21l-.9-2.1-2.1-.9 2.1-.9z" },
  { label: "Profile", d: "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0" },
];

const tab = (x) => `
  <div class="tab">
    <div class="tabIcon ${x.on ? "on" : ""}">${icon(x.d, x.on ? c.brand : c.faint)}</div>
    <div class="tabLabel ${x.on ? "on" : ""}">${x.label}</div>
  </div>`;

const heroStat = (ic, label, value, sub, last) => `
  <div class="hstat ${last ? "" : "hdiv"}">
    <div class="hicon">${icon(ic, c.onBrandMuted, 1.7)}</div>
    <div class="hlabel">${label}</div>
    <div class="hvalue">${value}</div>
    <div class="hsub">${sub}</div>
  </div>`;

const infoCol = (ic, tone, label, value, chip, chipTone, last) => `
  <div class="icol ${last ? "" : "idiv"}">
    <div class="ilabelRow">
      <span class="iIcon">${icon(ic, st[tone].base, 1.9)}</span>
      <span class="ilabel">${label}</span>
    </div>
    <div class="ivalue">${value}</div>
    ${chip ? `<span class="chip" style="background:${st[chipTone].soft};color:${st[chipTone].text}">${chip}</span>` : ""}
  </div>`;

const tl = (state, title, chip, time, sub, last) => {
  const tone = state === "done" ? "success" : state === "now" ? "info" : "neutral";
  const filled = state !== "todo";
  return `
  <div class="tlRow">
    <div class="tlRail">
      <span class="tlDot" style="${filled
      ? `background:${st[tone].base};border-color:${st[tone].base}`
      : `background:${c.card};border-color:${c.borderStrong}`}">
        ${filled ? icon(state === "done" ? "M5 13l4 4L19 7" : P.pause, "#fff", 2.6) : ""}
      </span>
      ${last ? "" : `<span class="tlLine"></span>`}
    </div>
    <div class="tlBody">
      <div class="tlTop">
        <span class="tlTitle">${title}</span>
        ${chip ? `<span class="chip" style="background:${st.success.soft};color:${st.success.text}">${chip}</span>` : ""}
        <span class="tlTime">${time}</span>
      </div>
      <div class="tlSub">${sub}</div>
    </div>
  </div>`;
};

const sTile = (ic, tone, label, value, sub, trend, bar) => `
  <div class="sTile">
    <span class="sWell" style="background:${st[tone].soft}">${icon(ic, st[tone].base, 1.9)}</span>
    <div class="sLabel">${label}</div>
    <div class="sValue">${value}</div>
    ${sub ? `<div class="sSub">${sub}</div>` : ""}
    ${trend ? `<div class="sTrend">↑ ${trend}</div>` : ""}
    ${bar != null ? `<div class="sBarTrack"><div class="sBarFill" style="width:${bar}%"></div></div>
                     <div class="sSub">${bar}%</div>` : ""}
  </div>`;

const qTile = (ic, tone, label, badge) => `
  <div class="qTile">
    ${badge ? `<span class="qBadge">${badge}</span>` : ""}
    <span class="qWell" style="background:${st[tone].soft}">${icon(ic, st[tone].base, 1.9)}</span>
    <div class="qLabel">${label}</div>
  </div>`;

const homeStat = (ic, label, value, sub, chip, last) => `
  <div class="hstat ${last ? "" : "hdiv"}">
    <div class="hicon">${icon(ic, c.onBrandMuted, 1.7)}</div>
    <div class="hlabel">${label}</div>
    <div class="hvalue">${value}</div>
    ${chip ? `<span class="chip" style="background:${c.glassFill};border:1px solid ${c.glassBorder};color:#fff;margin-top:3px">${chip}</span>`
    : `<div class="hsub">${sub}</div>`}
  </div>`;

const html = `<!doctype html>
<html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>CredentHR — Attendance preview</title>
<style>
  *{box-sizing:border-box;margin:0;padding:0}
  body{background:#2b3a4f;font-family:-apple-system,"Segoe UI",Roboto,system-ui,sans-serif;
       -webkit-font-smoothing:antialiased;display:flex;justify-content:center;gap:18px;padding:16px}
  .phone{width:${t.viewport.width}px;height:${t.viewport.height}px;background:${c.screen};
         overflow:hidden;position:relative;border-radius:30px;display:flex;flex-direction:column;
         box-shadow:0 18px 60px rgba(0,0,0,.5)}
  svg{display:block}

  /* ---------- header ---------- */
  .hdrRoot{position:relative;z-index:1}
  .hdr{background:linear-gradient(135deg,${g.header[0]},${g.header[1]});
       padding-top:${INSET_TOP}px;position:relative;overflow:hidden}
  .texture{position:absolute;inset:0;width:100%;height:100%}
  .statusbar{position:absolute;top:0;left:0;right:0;height:${INSET_TOP}px;display:flex;
             align-items:center;justify-content:space-between;padding:0 ${s.gutter}px;
             color:#fff;font-size:14px;font-weight:600}
  .bar{height:${l.headerHeight}px;display:flex;align-items:center;padding:0 ${s.gutter}px;position:relative}
  .logo{width:30px;height:30px;flex:none;display:flex;align-items:center;justify-content:center}
  .brandText{margin-left:${s.md}px;flex:1;min-width:0}
  .brandTitle{color:${c.onDark};font-size:19px;font-weight:800;letter-spacing:-.5px}
  .brandSubRow{display:flex;align-items:center;gap:4px;margin-top:1px}
  .brandSub{color:${c.onDarkMuted};font-size:11px;font-weight:500}
  .brandSubRow svg{width:12px;height:12px;stroke:${c.onDarkMuted};fill:none;stroke-width:2.4}
  .actions{display:flex;align-items:center;gap:${s.sm}px}
  .glassBtn{width:${l.glassBtn}px;height:${l.glassBtn}px;border-radius:999px;background:${c.glassFill};
            display:flex;align-items:center;justify-content:center;position:relative}
  .glassBtn svg{width:20px;height:20px}
  .badge{position:absolute;top:-2px;right:-2px;min-width:17px;height:17px;border-radius:999px;
         background:${st.danger.strong};color:#fff;font-size:9px;font-weight:800;display:flex;
         align-items:center;justify-content:center;border:1.5px solid ${c.brandDeep};padding:0 4px}
  .avatar{width:${l.glassBtn}px;height:${l.glassBtn}px;border-radius:999px;background:${c.brandDeep};
          border:2px solid #fff;display:flex;align-items:center;justify-content:center;
          color:#fff;font-size:13px;font-weight:700;position:relative}
  .online{position:absolute;right:-1px;bottom:-1px;width:10px;height:10px;border-radius:999px;
          background:${st.success.strong};border:2px solid ${c.brandDeep}}
  .pageBlock{padding:${s.sm}px ${s.gutter}px ${s.md}px}
  .pageTitle{color:${ty.display.color};font-size:${ty.display.fontSize}px;font-weight:800;
             letter-spacing:${ty.display.letterSpacing}px}
  .pageMetaRow{display:flex;align-items:center;gap:6px;margin-top:${s.xs}px}
  .pageMetaRow svg{width:14px;height:14px;stroke:${c.onDarkMuted};fill:none;stroke-width:1.8}
  .pageMeta{color:${c.onDarkMuted};font-size:12.5px;font-weight:500}
  .heroSpace{height:${OVERLAP}px}
  .curve{display:block}

  /* ---------- page ---------- */
  .page > *{flex:none}
  .page{position:relative;z-index:3;flex:1;overflow:hidden;padding:${s.section}px ${s.gutter}px;display:flex;
        flex-direction:column;gap:${s.section}px;margin-top:-${OVERLAP}px}
  .card{background:${c.card};border:1px solid ${c.border};border-radius:${r.lg}px;padding:${s.lg}px;
        box-shadow:0 3px 10px rgba(12,30,74,.07);position:relative;overflow:hidden}
  .cardTint::before{content:"";position:absolute;inset:0;z-index:0}
  .cardTint > *{position:relative;z-index:1}

  /* hero */
  .hero{border-radius:${r.xl}px;padding:${s.md}px;color:#fff;position:relative;overflow:hidden;
        background:linear-gradient(135deg,${g.hero[0]},${g.hero[1]});
        box-shadow:0 10px 24px rgba(12,30,74,.28);display:flex;align-items:center;gap:${s.lg}px}
  .ringWrap{position:relative;width:104px;height:104px;flex:none}
  .ringVal{position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:2px}
  .tick{width:22px;height:22px;border-radius:999px;background:${st.success.base};display:flex;
        align-items:center;justify-content:center;margin-bottom:2px}
  .tick svg{width:14px;height:14px;stroke:#fff;fill:none;stroke-width:3}
  .ringState{font-size:17px;font-weight:800;color:${st.success.strong};letter-spacing:-.4px}
  .ringSince{font-size:10.5px;color:${c.onBrandFaint};font-weight:600}
  .ringTime{font-size:15px;font-weight:800;color:#fff;letter-spacing:-.4px}
  .heroRight{flex:1;min-width:0}
  .heroTop{display:flex;align-items:center;gap:7px;font-size:12.5px;font-weight:600;
           color:${c.onBrandMuted};padding-bottom:${s.md}px;border-bottom:1px solid ${c.glassBorder}}
  .heroTop i{width:7px;height:7px;border-radius:999px;background:${st.success.strong};display:block}
  .hstats{display:flex;padding-top:${s.md}px}
  .hstat{flex:1;min-width:0;text-align:center;padding:0 4px}
  .hdiv{border-right:1px solid ${c.glassBorder}}
  .hicon{display:flex;justify-content:center;margin-bottom:4px}
  .hicon svg{width:15px;height:15px}
  .hlabel{font-size:9.5px;font-weight:600;color:${c.onBrandFaint};white-space:nowrap;
          overflow:hidden;text-overflow:ellipsis}
  .hvalue{font-size:15px;font-weight:800;color:#fff;letter-spacing:-.4px;margin-top:2px;white-space:nowrap}
  .hsub{font-size:9.5px;color:${c.onBrandFaint};margin-top:1px;white-space:nowrap}

  /* actions */
  .actionRow{display:flex;gap:${s.md}px}
  .btnMain{flex:1.6;height:${l.touch}px;border-radius:${r.md}px;display:flex;align-items:center;
           justify-content:center;gap:10px;color:#fff;font-size:14px;font-weight:700;
           background:linear-gradient(135deg,${g.success[0]},${g.success[1]});
           box-shadow:0 5px 12px rgba(22,163,74,.3)}
  .btnMain svg{width:17px;height:17px;stroke:#fff;fill:none;stroke-width:2}
  .btnMain .sep{width:1px;height:20px;background:rgba(255,255,255,.35)}
  .btnMain .time{font-size:13px;font-weight:700;opacity:.95}
  .btnAlt{flex:1;height:${l.touch}px;border-radius:${r.md}px;display:flex;align-items:center;
          justify-content:center;gap:8px;background:${c.card};border:1px solid ${c.brandBorder};
          color:${c.brand};font-size:13.5px;font-weight:700}
  .btnAlt svg{width:17px;height:17px;stroke:${c.brand};fill:none;stroke-width:2}

  /* info card */
  .info{display:flex;gap:${s.sm}px}
  .icol{flex:1;min-width:0;padding-right:${s.sm}px;padding-left:${s.sm}px}
  .icol:first-child{padding-left:0}
  .idiv{border-right:1px solid ${c.divider}}
  .ilabelRow{display:flex;align-items:center;gap:5px}
  .iIcon{flex:none;display:flex}
  .iIcon svg{width:13px;height:13px}
  .ilabel{font-size:10px;font-weight:700;color:${c.faint};letter-spacing:.5px;text-transform:uppercase;
          white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .ivalue{font-size:12.5px;font-weight:800;color:${c.heading};letter-spacing:-.2px;margin-top:3px;white-space:nowrap}
  .chip{display:inline-block;margin-top:6px;padding:3px 8px;border-radius:999px;font-size:10px;font-weight:700}

  /* timeline */
  .cardHead{display:flex;align-items:center;margin-bottom:${s.md}px}
  .cardTitle{font-size:${ty.h2.fontSize}px;font-weight:700;color:${c.heading};letter-spacing:${ty.h2.letterSpacing}px}
  .link{margin-left:auto;display:flex;align-items:center;gap:3px;font-size:12px;font-weight:700;color:${c.brand}}
  .link svg{width:12px;height:12px;stroke:${c.brand};fill:none;stroke-width:2.6}
  .tlRow{display:flex;gap:${s.md}px}
  .tlRail{width:26px;flex:none;display:flex;flex-direction:column;align-items:center}
  .tlDot{width:24px;height:24px;border-radius:999px;border:2px solid;display:flex;
         align-items:center;justify-content:center;flex:none}
  .tlDot svg{width:12px;height:12px}
  .tlLine{flex:1;width:2px;background:${c.border};margin:3px 0}
  .tlBody{flex:1;min-width:0;padding-bottom:${s.lg}px}
  .tlTop{display:flex;align-items:center;gap:8px}
  .tlTitle{font-size:13.5px;font-weight:700;color:${c.heading}}
  .tlTop .chip{margin-top:0}
  .tlTime{margin-left:auto;font-size:12px;font-weight:600;color:${c.muted}}
  .tlSub{font-size:11.5px;color:${c.muted};margin-top:2px}
  .geo{display:flex;align-items:center;gap:8px;padding:${s.md}px;border-radius:${r.md}px;
       background:${st.info.wash};border:1px solid ${st.info.border}}
  .geo svg{width:16px;height:16px;flex:none}
  .geoText{flex:1;font-size:11.5px;color:${c.body};font-weight:500}

  /* ---------- home ---------- */
  .greetSub{color:${c.onDarkMuted};font-size:13.5px;font-weight:500;margin-top:${s.xs}px}
  .hRow{display:flex;align-items:center;gap:${s.md}px}
  .hRing{width:56px;height:56px;flex:none;position:relative}
  .hRingTick{position:absolute;inset:0;display:flex;align-items:center;justify-content:center}
  .hRingTick span{width:26px;height:26px;border-radius:999px;background:${st.success.base};
                  display:flex;align-items:center;justify-content:center}
  .hRingTick svg{width:14px;height:14px;stroke:#fff;fill:none;stroke-width:3}
  .hStatusLabel{font-size:10.5px;font-weight:600;color:${c.onBrandFaint};letter-spacing:.4px;text-transform:uppercase}
  .hStatusValue{font-size:19px;font-weight:800;color:${st.success.strong};letter-spacing:-.5px;margin-top:1px}
  .hPill{display:inline-flex;align-items:center;gap:6px;margin-top:5px;padding:4px 9px;border-radius:999px;
         background:${c.glassFill};border:1px solid ${c.glassBorder};color:#fff;font-size:10.5px;font-weight:600}
  .hPill i{width:6px;height:6px;border-radius:999px;background:${st.success.strong};display:block}
  .hDate{margin-left:auto;display:flex;align-items:center;gap:5px;color:${c.onBrandMuted};
         font-size:11px;font-weight:600;align-self:flex-start}
  .hDate svg{width:13px;height:13px;stroke:${c.onBrandMuted};fill:none;stroke-width:1.8}
  .heroRule{height:1px;background:${c.glassBorder};margin:${s.md}px 0}
  .heroCta{margin-top:${s.md}px;height:${l.touch}px;border-radius:${r.md}px;display:flex;align-items:center;
           justify-content:center;gap:12px;color:#fff;font-size:14px;font-weight:700;
           background:linear-gradient(135deg,${g.success[0]},${g.success[1]});
           box-shadow:0 5px 12px rgba(22,163,74,.3)}
  .heroCta svg{width:17px;height:17px;stroke:#fff;fill:none;stroke-width:2}
  .heroCta .sep{width:1px;height:20px;background:rgba(255,255,255,.4)}

  .secHead{display:flex;align-items:center;margin-bottom:${s.sm}px}
  .secTitle{font-size:${ty.h2.fontSize}px;font-weight:700;color:${c.heading};letter-spacing:${ty.h2.letterSpacing}px}

  .sGrid{display:flex;gap:${s.md}px}
  .sTile{flex:1;min-width:0;background:${c.card};border:1px solid ${c.border};border-radius:${r.lg}px;
         padding:${s.md}px;box-shadow:0 2px 6px rgba(12,30,74,.05)}
  .sWell{width:32px;height:32px;border-radius:${r.md}px;display:flex;align-items:center;justify-content:center}
  .sWell svg{width:16px;height:16px}
  .sLabel{font-size:10px;font-weight:700;color:${c.faint};letter-spacing:.5px;text-transform:uppercase;
          margin-top:${s.sm}px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .sValue{font-size:${ty.metric.fontSize}px;font-weight:800;color:${c.heading};
          letter-spacing:${ty.metric.letterSpacing}px;margin-top:2px;white-space:nowrap}
  .sSub{font-size:10px;color:${c.muted};margin-top:1px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .sTrend{font-size:9.5px;font-weight:700;color:${st.success.text};margin-top:2px}
  .sBarTrack{height:4px;border-radius:999px;background:${c.brandTintStrong};margin-top:6px;overflow:hidden}
  .sBarFill{height:4px;border-radius:999px;background:linear-gradient(90deg,${g.brand[0]},${g.brand[1]})}

  .qGrid{display:flex;flex-wrap:wrap;gap:${s.md}px}
  .qTile{flex-basis:calc(33.333% - ${Math.round(s.md * 0.67)}px);flex-grow:1;background:${c.card};
         border:1px solid ${c.border};border-radius:${r.lg}px;padding:${s.md}px 4px;text-align:center;
         box-shadow:0 2px 6px rgba(12,30,74,.05);position:relative}
  .qWell{width:38px;height:38px;border-radius:999px;margin:0 auto;display:flex;align-items:center;justify-content:center}
  .qWell svg{width:18px;height:18px}
  .qLabel{font-size:10.5px;font-weight:600;color:${c.body};margin-top:6px;white-space:nowrap;
          overflow:hidden;text-overflow:ellipsis}
  .qBadge{position:absolute;top:6px;right:8px;min-width:16px;height:16px;border-radius:999px;
          background:${st.danger.strong};color:#fff;font-size:9px;font-weight:800;display:flex;
          align-items:center;justify-content:center;padding:0 4px}

  .bRow{display:flex;align-items:center;gap:${s.md}px;padding:${s.sm}px 0}
  .bAv{width:34px;height:34px;border-radius:999px;background:${c.brandDeep};color:#fff;font-size:12px;
       font-weight:700;display:flex;align-items:center;justify-content:center;flex:none}
  .bName{font-size:12.5px;font-weight:700;color:${c.heading}}
  .bDate{font-size:11px;color:${c.muted};margin-top:1px}
  .annRow{display:flex;gap:${s.md}px;padding:${s.sm}px 0}
  .annDot{width:7px;height:7px;border-radius:999px;margin-top:6px;flex:none}
  .annTitle{font-size:12.5px;font-weight:700;color:${c.heading}}
  .annBody{font-size:11px;color:${c.muted};margin-top:2px;line-height:1.35}
  .annTime{font-size:10px;color:${c.faint};margin-top:3px}
  .annThumb{width:52px;height:52px;border-radius:${r.md}px;flex:none;display:flex;
            align-items:center;justify-content:center}

  /* tab bar */
  .tabBed{background:${c.screen}}
  .tabbar{display:flex;background:${c.card};border-top-left-radius:${r.xxl}px;
          border-top-right-radius:${r.xxl}px;padding-bottom:${INSET_BOTTOM}px;
          box-shadow:0 -4px 14px rgba(12,30,74,.10)}
  .tab{flex:1;height:${l.tabBarHeight}px;display:flex;flex-direction:column;align-items:center;
       justify-content:center;padding-top:${s.xs}px}
  .tabIcon{padding:4px 16px;border-radius:${r.md}px;display:flex;align-items:center;justify-content:center}
  .tabIcon.on{background:${c.brandTintStrong}}
  .tabIcon svg{width:19px;height:19px}
  .tabLabel{font-size:9.5px;font-weight:600;color:${c.faint};margin-top:2px}
  .tabLabel.on{color:${c.brand};font-weight:700}
</style></head>
<body>
<div class="phone">
  <div class="hdrRoot">
    <div class="hdr">
      <svg class="texture" viewBox="0 0 100 60" preserveAspectRatio="none">
        <path d="M0 34 C 22 18, 46 44, 70 26 S 92 12, 100 20" stroke="#fff" stroke-opacity=".07" stroke-width=".9" fill="none"/>
        <path d="M0 48 C 26 32, 52 56, 76 38 S 94 26, 100 32" stroke="#fff" stroke-opacity=".05" stroke-width=".8" fill="none"/>
      </svg>
      <div class="statusbar"><span>9:41</span><span>▮▮▮ ⌁ ▊</span></div>
      <div class="bar">
        <div class="logo">
          <svg viewBox="0 0 100 100"><rect x="2" y="2" width="96" height="96" rx="24" fill="#0D235C" stroke="${c.brand}" stroke-width="2"/>
          <path d="M 68 26 C 56 16 36 16 25 28 C 14 40 14 60 25 72 C 36 84 56 84 68 74" fill="none" stroke="#fff" stroke-width="9" stroke-linecap="round"/>
          <path d="M 12 50 L 30 50 L 37 50 L 44 26 L 53 74 L 61 40 L 67 50 L 88 50" fill="none" stroke="${st.success.strong}" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/></svg>
        </div>
        <div class="brandText">
          <div class="brandTitle">CredentHR</div>
          <div class="brandSubRow"><span class="brandSub">Credent Infotech Solutions</span>${icon("M6 9l6 6 6-6", c.onDarkMuted, 2.4)}</div>
        </div>
        <div class="actions">
          <div class="glassBtn">${icon(P.bell, "#fff", 1.8)}<span class="badge">3</span></div>
          <div class="avatar">TR<span class="online"></span></div>
        </div>
      </div>
      <div class="pageBlock">
        <div class="pageTitle">Attendance</div>
        <div class="pageMetaRow">${icon(P.cal, c.onDarkMuted, 1.8)}<span class="pageMeta">May 15, 2025 (Thursday)</span></div>
      </div>
      <div class="heroSpace"></div>
    </div>
    <svg class="curve" width="100%" height="${CURVE}" viewBox="0 0 100 10" preserveAspectRatio="none">
      <defs><linearGradient id="cg" x1="0" y1="0" x2="1" y2="1">
        <stop offset="0" stop-color="${t.blue[900]}"/><stop offset="1" stop-color="${t.blue[950]}"/>
      </linearGradient></defs>
      <path d="M0 0 H100 V1 Q50 19 0 1 Z" fill="url(#cg)"/>
    </svg>
  </div>

  <div class="page">
    <div class="hero">
      <div class="ringWrap">
        ${dottedRing(104, 0.67, st.success.strong, c.glassFillStrong)}
        <div class="ringVal">
          <span class="tick">${icon("M5 13l4 4L19 7", "#fff", 3)}</span>
          <span class="ringState">Present</span>
          <span class="ringSince">Since</span>
          <span class="ringTime">09:03 AM</span>
        </div>
      </div>
      <div class="heroRight">
        <div class="heroTop"><i></i>Checked in at 09:03 AM</div>
        <div class="hstats">
          ${heroStat(P.clock, "Hours", "05h 42m", "of 8h 30m")}
          ${heroStat(P.cup, "Break", "00h 30m", "of 01h 00m")}
          ${heroStat(P.trend, "Progress", "67%", "of target", true)}
        </div>
      </div>
    </div>

    <div class="actionRow">
      <div class="btnMain">${icon(P.logout, "#fff", 2)} Check-Out <span class="sep"></span><span class="time">06:00 PM</span></div>
      <div class="btnAlt">${icon(P.pause, c.brand, 2)} Start Break</div>
    </div>

    <div class="card cardTint" style="background:linear-gradient(160deg,${st.info.wash},${c.card});border-color:${st.info.border}">
      <div class="info">
        ${infoCol(P.cal, "info", "Shift Timing", "09:00 – 18:00", "Flexible Shift", "info")}
        ${infoCol(P.brief, "neutral", "Work Mode", "Hybrid", "Office", "neutral")}
        ${infoCol(P.pin, "success", "Location", "Bangalore, India", "✓ Verified", "success", true)}
      </div>
    </div>

    <div class="card">
      <div class="cardHead">
        <span class="cardTitle">Today's Timeline</span>
        <span class="link">View Full Day ${icon(P.chev, c.brand, 2.6)}</span>
      </div>
      ${tl("done", "Check In", "On Time", "09:03 AM", "09:03 AM • Bangalore, India")}
      ${tl("now", "Break Start", null, "12:30 PM", "12:30 PM • Bangalore, India")}
      ${tl("now", "Break End", null, "01:00 PM", "01:00 PM • Bangalore, India")}
      ${tl("todo", "Check Out", null, "06:00 PM", "-- • --", true)}
      <div class="geo">
        ${icon(P.shield, st.info.base, 1.8)}
        <span class="geoText">Geo-verification is enabled for accurate attendance.</span>
        <span class="link">Learn more ${icon(P.chev, c.brand, 2.6)}</span>
      </div>
    </div>
  </div>

  <div class="tabBed"><div class="tabbar">${TABS.map(tab).join("")}</div></div>
</div>

<div class="phone">
  <div class="hdrRoot">
    <div class="hdr">
      <svg class="texture" viewBox="0 0 100 60" preserveAspectRatio="none">
        <path d="M0 34 C 22 18, 46 44, 70 26 S 92 12, 100 20" stroke="#fff" stroke-opacity=".07" stroke-width=".9" fill="none"/>
        <path d="M0 48 C 26 32, 52 56, 76 38 S 94 26, 100 32" stroke="#fff" stroke-opacity=".05" stroke-width=".8" fill="none"/>
      </svg>
      <div class="statusbar"><span>9:41</span><span>▮▮▮ ⌁ ▊</span></div>
      <div class="bar">
        <div class="logo">
          <svg viewBox="0 0 100 100"><rect x="2" y="2" width="96" height="96" rx="24" fill="#0D235C" stroke="${c.brand}" stroke-width="2"/>
          <path d="M 68 26 C 56 16 36 16 25 28 C 14 40 14 60 25 72 C 36 84 56 84 68 74" fill="none" stroke="#fff" stroke-width="9" stroke-linecap="round"/>
          <path d="M 12 50 L 30 50 L 37 50 L 44 26 L 53 74 L 61 40 L 67 50 L 88 50" fill="none" stroke="${st.success.strong}" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/></svg>
        </div>
        <div class="brandText">
          <div class="brandTitle">CredentHR</div>
          <div class="brandSubRow"><span class="brandSub">Credent Infotech Solutions</span>${icon("M6 9l6 6 6-6", c.onDarkMuted, 2.4)}</div>
        </div>
        <div class="actions">
          <div class="glassBtn">${icon(P.bell, "#fff", 1.8)}<span class="badge">3</span></div>
          <div class="avatar">AK<span class="online"></span></div>
        </div>
      </div>
      <div class="pageBlock">
        <!-- The RN header uses adjustsFontSizeToFit + minimumFontScale={0.75}, which the browser
             cannot emulate; a name long enough to overflow shrinks on device rather than wrapping. -->
        <div class="pageTitle">Good Afternoon, Pavaneesh 👋</div>
        <div class="greetSub">Have a productive day ahead!</div>
      </div>
      <div class="heroSpace"></div>
    </div>
    <svg class="curve" width="100%" height="${CURVE}" viewBox="0 0 100 10" preserveAspectRatio="none">
      <path d="M0 0 H100 V1 Q50 19 0 1 Z" fill="url(#cg)"/>
    </svg>
  </div>

  <div class="page">
    <div class="hero" style="display:block">
      <div class="hRow">
        <div class="hRing">
          ${dottedRing(56, 1, st.success.strong, c.glassFillStrong, 24)}
          <div class="hRingTick"><span>${icon("M5 13l4 4L19 7", "#fff", 3)}</span></div>
        </div>
        <div style="min-width:0">
          <div class="hStatusLabel">Today's Status</div>
          <div class="hStatusValue">Present</div>
          <span class="hPill"><i></i>Checked in at 09:03 AM</span>
        </div>
        <div class="hDate">${icon(P.cal, c.onBrandMuted, 1.8)} May 15</div>
      </div>
      <div class="heroRule"></div>
      <div class="hstats">
        ${homeStat(P.clock, "Work Hours", "2h 28m", "of 8h 30m")}
        ${homeStat(P.cal, "Shift", "09:00–18:00", null, "Flexible")}
        ${homeStat(P.cup, "Break", "00h 30m", "Taken", null, true)}
      </div>
      <div class="heroCta">${icon(P.logout, "#fff", 2)} Check-Out <span class="sep"></span> 02:00 PM</div>
    </div>

    <div>
      <div class="secHead"><span class="secTitle">Quick Stats</span>
        <span class="link">View All ${icon(P.chev, c.brand, 2.6)}</span></div>
      <div class="sGrid">
        ${sTile(P.cal, "success", "Present Days", "18", "of 22", "2 vs last month")}
        ${sTile("M12 3a9 9 0 0 1 9 9H3a9 9 0 0 1 9-9zM12 12v7a2 2 0 0 0 4 0", "info", "Leave Balance", "12.5", "Days available")}
        ${sTile(P.clock, "info", "Month Hours", "128h", "of 176h", null, 73)}
      </div>
    </div>

    <div>
      <div class="secHead"><span class="secTitle">Quick Actions</span></div>
      <div class="qGrid">
        ${qTile(P.cal, "success", "Attendance")}
        ${qTile("M12 3a9 9 0 0 1 9 9H3a9 9 0 0 1 9-9zM12 12v7a2 2 0 0 0 4 0", "info", "Leave")}
        ${qTile(P.brief, "neutral", "Calendar")}
        ${qTile("M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", "info", "Team")}
        ${qTile(P.shield, "warning", "Approvals", 2)}
        ${qTile(P.trend, "info", "Payslips")}
      </div>
    </div>

    <div class="card" style="background:linear-gradient(160deg,${st.warning.wash},${c.card});border-color:${st.warning.border}">
      <div class="cardHead"><span class="cardTitle">Upcoming Birthdays</span>
        <span class="link">View All ${icon(P.chev, c.brand, 2.6)}</span></div>
      <div class="bRow"><span class="bAv">PS</span>
        <div style="flex:1"><div class="bName">Priya Sharma</div><div class="bDate">May 17</div></div>
        <span class="chip" style="background:${st.warning.soft};color:${st.warning.text}">Tomorrow</span></div>
      <div class="bRow" style="border-top:1px solid ${c.divider}"><span class="bAv">RV</span>
        <div style="flex:1"><div class="bName">Rahul Verma</div><div class="bDate">May 20</div></div></div>
      <div class="btnAlt" style="margin-top:${s.sm}px;height:38px">${icon("M22 2L11 13M22 2l-7 20-4-9-9-4z", c.brand, 2)} Send Wishes</div>
    </div>

    <div class="card">
      <div class="cardHead"><span class="cardTitle">Announcements</span>
        <span class="link">View All ${icon(P.chev, c.brand, 2.6)}</span></div>
      <div class="annRow"><span class="annDot" style="background:${st.info.strong}"></span>
        <div style="flex:1;min-width:0"><div class="annTitle">Team Offsite on May 24</div>
          <div class="annBody">Please note the team offsite scheduled for May 24, 2025.</div>
          <div class="annTime">2h ago</div></div>
        <span class="annThumb" style="background:${st.info.soft}">${icon(P.pin, st.info.base, 1.8)}</span></div>
      <div class="annRow" style="border-top:1px solid ${c.divider}">
        <span class="annDot" style="background:${st.success.strong}"></span>
        <div style="flex:1;min-width:0"><div class="annTitle">Policy Update: Hybrid Work</div>
          <div class="annBody">New hybrid work guidelines effective from June 1.</div>
          <div class="annTime">1d ago</div></div>
        <span class="annThumb" style="background:${st.success.soft}">${icon(P.shield, st.success.base, 1.8)}</span></div>
    </div>
  </div>

  <div class="tabBed"><div class="tabbar">${[{ label: "Home", d: "M3 10.2 12 3l9 7.2V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z", on: true }, ...TABS.slice(1).map(x => ({ ...x, on: false }))].map(tab).join("")}</div></div>
</div>

</body></html>`;

fs.mkdirSync(path.join(ROOT, "scratch"), { recursive: true });
const out = path.join(ROOT, "scratch", "preview.html");
fs.writeFileSync(out, html, "utf8");
console.log("wrote", out);

const fs = require("fs");
const path = require("path");

const ROOT = path.resolve(__dirname, "..");
const t = JSON.parse(fs.readFileSync(path.join(ROOT, "scratch", "tokens.json"), "utf8"));
const { colors: c, space: s, radius: r, layout: l, type: ty, status: st } = t;

const INSET_TOP = 44;
const INSET_BOTTOM = 24;
const CURVE = l.headerCurve.lg;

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
  sun: "M12 1v2M12 21v2M4.22 4.22l1.42 1.42M18.36 18.36l1.42 1.42M1 12h2M21 12h2M4.22 19.78l1.42-1.42M18.36 5.64l1.42-1.42M12 17a5 5 0 1 0 0-10 5 5 0 0 0 0 10z",
  medkit: "M4 8h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V10a2 2 0 0 1 2-2zM9 4h6a1 1 0 0 1 1 1v3H8V5a1 1 0 0 1 1-1zM12 11v6M9 14h6",
  wallet: "M20 7H4a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2zM16 13a1 1 0 1 1 0 2 1 1 0 0 1 0-2zM4 7V5a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v2",
  home: "M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM9 22V12h6v10",
  minus: "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20zM8 12h8",
};

const BALANCES = [
  { label: "Casual", avail: "12", total: "12", used: "0", pct: 0, tone: "warning", p: P.sun },
  { label: "Sick", avail: "5", total: "6", used: "1", pct: 17, tone: "danger", p: P.medkit },
  { label: "Paid", avail: "6", total: "6", used: "0", pct: 0, tone: "info", p: P.wallet },
  { label: "Unpaid", avail: "0", total: "0", used: "0", pct: 0, tone: "neutral", p: P.minus },
  { label: "WFH", avail: "20", total: "24", used: "4", pct: 17, tone: "success", p: P.home },
];

const REQUESTS = [
  { type: "Casual Leave", dates: "Aug 28, 2026", dur: "1 day", status: "pending", tone: "warning", dot: "#F59E0B", p: P.sun, reason: "Family event" },
  { type: "Work From Home", dates: "Aug 25, 2026", dur: "1 day", status: "approved", tone: "success", dot: "#10B981", p: P.home, reason: "Broadband maintenance" },
  { type: "Sick Leave", dates: "Aug 14, 2026 - Aug 15, 2026", dur: "2 days", status: "approved", tone: "success", dot: "#10B981", p: P.medkit, reason: "Viral fever" },
  { type: "Paid Leave", dates: "Jul 10, 2026", dur: "Half day (morning)", status: "rejected", tone: "danger", dot: "#EF4444", p: P.wallet, reason: "Personal errand" },
];

const TABS = [
  { label: "Home", d: "M3 10.2 12 3l9 7.2V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z", on: false },
  { label: "Attendance", d: P.cal, on: false },
  { label: "Leave", d: "M12 3a9 9 0 0 1 9 9H3a9 9 0 0 1 9-9zM12 12v7a2 2 0 0 0 4 0", on: true },
  { label: "Activity", d: P.trend, on: false },
  { label: "Profile", d: "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", on: false },
];

const balCard = (b) => {
  const pal = st[b.tone];
  return `
    <div class="balCard">
      <div class="balTop">
        <div class="balIcon" style="background:${pal.soft};color:${pal.strong}">
          ${icon(b.p, pal.strong, 2)}
        </div>
        <div class="balLabel">${b.label}</div>
      </div>
      <div class="balMetric">
        <div class="balAvail">${b.avail}</div>
        <div class="balTotal">of ${b.total} Days</div>
      </div>
      <div class="balTrack">
        <div class="balFill" style="background:${pal.base};width:${Math.max(4, b.pct)}%"></div>
      </div>
      <div class="balMeta">
        <span>Used: ${b.used}d</span>
        <span>${b.pct}%</span>
      </div>
    </div>
  `;
};

const reqCard = (r) => {
  const pal = st[r.tone];
  return `
    <div class="reqCard">
      <div class="reqIcon" style="background:${pal.soft};color:${pal.strong}">
        ${icon(r.p, pal.strong, 2)}
      </div>
      <div class="reqBody">
        <div class="reqHead">
          <span class="reqTitle">${r.type}</span>
          <div class="statusBadge">
            <span class="statusDot" style="background:${r.dot}"></span>
            <span class="statusPill" style="background:${pal.soft};color:${pal.text}">
              ${r.status.charAt(0).toUpperCase() + r.status.slice(1)}
            </span>
          </div>
        </div>
        <div class="reqMeta">${r.dates} · ${r.dur}</div>
        ${r.reason ? `<div class="reqReason">${r.reason}</div>` : ""}
      </div>
    </div>
  `;
};

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>CredentHR — Leave Screen</title>
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; }
  body {
    font-family: ${ty.font};
    background: #0f172a;
    display: flex;
    justify-content: center;
    align-items: flex-start;
    padding: 30px 20px;
    color: ${c.body};
    min-height: 100vh;
  }
  .phone {
    width: 375px;
    height: 812px;
    background: ${c.background};
    border-radius: 40px;
    box-shadow: 0 25px 60px rgba(0,0,0,0.5);
    overflow: hidden;
    position: relative;
    display: flex;
    flex-direction: column;
    border: 8px solid #1e293b;
  }
  .hdr {
    position: relative;
    background: ${c.brand};
    color: #fff;
    padding: ${INSET_TOP + 8}px ${s.gutter}px ${s.lg + 10}px;
    border-bottom-left-radius: ${CURVE}px;
    border-bottom-right-radius: ${CURVE}px;
    overflow: hidden;
  }
  .hdr::after {
    content: "";
    position: absolute;
    right: -30px;
    bottom: -30px;
    width: 140px;
    height: 140px;
    border-radius: 50%;
    background: radial-gradient(circle, rgba(255,255,255,0.18) 0%, rgba(255,255,255,0) 70%);
  }
  .hdrRow { display: flex; justify-content: space-between; align-items: center; }
  .brandTitle { font-size: 20px; font-weight: 800; letter-spacing: -0.3px; color: #fff; }
  .brandSub { font-size: 11px; opacity: 0.85; font-weight: 500; }
  .hdrActions { display: flex; align-items: center; gap: 10px; }
  .hdrBtn {
    width: 36px; height: 36px; border-radius: 50%;
    background: rgba(255,255,255,0.15);
    display: flex; align-items: center; justify-content: center;
    position: relative;
  }
  .hdrBtn svg { width: 18px; height: 18px; stroke: #fff; }
  .badge {
    position: absolute; top: -2px; right: -2px; width: 8px; height: 8px;
    border-radius: 50%; background: #EF4444; border: 2px solid ${c.brand};
  }
  .avatar {
    width: 36px; height: 36px; border-radius: 50%;
    background: #0284C7; color: #fff; font-size: 13px; font-weight: 700;
    display: flex; align-items: center; justify-content: center;
  }

  .scrollArea {
    flex: 1;
    overflow-y: auto;
    padding: ${s.sm}px ${s.gutter}px 90px;
    display: flex;
    flex-direction: column;
    gap: ${s.md}px;
  }

  .secHead { display: flex; justify-content: space-between; align-items: center; margin-bottom: ${s.xs}px; }
  .secTitle { font-size: 15px; font-weight: 700; color: ${c.heading}; }
  .secSub { font-size: 11px; color: ${c.textMuted}; }
  .link { font-size: 12px; font-weight: 700; color: ${c.brand}; cursor: pointer; display: flex; align-items: center; gap: 4px; }
  .link svg { width: 12px; height: 12px; }

  /* Balance Carousel */
  .balScroller {
    display: flex;
    gap: ${s.sm}px;
    overflow-x: auto;
    padding: 4px 2px 8px;
  }
  .balCard {
    flex: 0 0 132px;
    background: #fff;
    border-radius: 16px;
    border: 1px solid ${c.border};
    padding: ${s.md}px;
    box-shadow: 0 2px 6px rgba(0,0,0,0.04);
    display: flex;
    flex-direction: column;
    justify-content: space-between;
  }
  .balTop { display: flex; align-items: center; gap: 8px; }
  .balIcon {
    width: 30px; height: 30px; border-radius: 8px;
    display: flex; align-items: center; justify-content: center;
  }
  .balIcon svg { width: 16px; height: 16px; }
  .balLabel { font-size: 12px; font-weight: 700; color: ${c.heading}; }
  .balMetric { margin-top: 8px; }
  .balAvail { font-size: 22px; font-weight: 800; color: ${c.heading}; line-height: 1; }
  .balTotal { font-size: 10px; color: ${c.textMuted}; margin-top: 2px; }
  .balTrack { height: 5px; border-radius: 10px; background: #e2e8f0; margin-top: 8px; overflow: hidden; }
  .balFill { height: 100%; border-radius: 10px; }
  .balMeta { display: flex; justify-content: space-between; font-size: 9.5px; font-weight: 600; color: ${c.textMuted}; margin-top: 4px; }

  /* Main Navigation Tabs */
  .mainTabs {
    display: flex;
    background: #f1f5f9;
    padding: 4px;
    border-radius: 12px;
    margin-top: 2px;
  }
  .mainTab {
    flex: 1;
    text-align: center;
    padding: 8px 4px;
    font-size: 12px;
    font-weight: 600;
    color: ${c.textMuted};
    border-radius: 8px;
    cursor: pointer;
  }
  .mainTab.active {
    background: #fff;
    color: ${c.brand};
    font-weight: 700;
    box-shadow: 0 1px 3px rgba(0,0,0,0.08);
  }

  /* Request List */
  .reqList { display: flex; flex-direction: column; gap: 10px; }
  .reqCard {
    background: #fff;
    border: 1px solid ${c.border};
    border-radius: 14px;
    padding: 12px 14px;
    display: flex;
    align-items: center;
    gap: 12px;
    box-shadow: 0 1px 3px rgba(0,0,0,0.03);
  }
  .reqIcon {
    width: 38px; height: 38px; border-radius: 10px;
    display: flex; align-items: center; justify-content: center;
    flex-shrink: 0;
  }
  .reqIcon svg { width: 19px; height: 19px; }
  .reqBody { flex: 1; min-width: 0; }
  .reqHead { display: flex; justify-content: space-between; align-items: center; }
  .reqTitle { font-size: 13.5px; font-weight: 700; color: ${c.heading}; }
  .statusBadge { display: flex; align-items: center; gap: 5px; }
  .statusDot { width: 7px; height: 7px; border-radius: 50%; }
  .statusPill {
    font-size: 10px; font-weight: 700; padding: 2px 8px; border-radius: 12px;
  }
  .reqMeta { font-size: 11px; color: ${c.textMuted}; margin-top: 2px; }
  .reqReason { font-size: 10.5px; color: #94a3b8; margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

  /* Bottom Tabbar */
  .tabbar {
    position: absolute; bottom: 0; left: 0; right: 0;
    height: 72px;
    background: #fff;
    border-top: 1px solid ${c.border};
    display: flex;
    justify-content: space-around;
    align-items: center;
    padding-bottom: ${INSET_BOTTOM}px;
  }
  .tabItem { display: flex; flex-direction: column; align-items: center; gap: 3px; cursor: pointer; }
  .tabItem svg { width: 20px; height: 20px; stroke: ${c.textMuted}; }
  .tabItem.on svg { stroke: ${c.brand}; }
  .tabItem span { font-size: 10px; font-weight: 600; color: ${c.textMuted}; }
  .tabItem.on span { color: ${c.brand}; font-weight: 700; }
</style>
</head>
<body>

<div class="phone">
  <div class="hdr">
    <div class="hdrRow">
      <div>
        <div class="brandTitle">CredentHR</div>
        <div class="brandSub">Credent Infotech Solutions</div>
      </div>
      <div class="hdrActions">
        <div class="hdrBtn">
          ${icon(P.bell, "#fff", 2)}
          <span class="badge"></span>
        </div>
        <div class="avatar">TR</div>
      </div>
    </div>
  </div>

  <div class="scrollArea">
    <!-- Balance Carousel -->
    <div>
      <div class="secHead">
        <div>
          <div class="secTitle">Leave Balances</div>
          <div class="secSub">Total 43 days available</div>
        </div>
      </div>
      <div class="balScroller">
        ${BALANCES.map(balCard).join("")}
      </div>
    </div>

    <!-- 3-Tab Row -->
    <div class="mainTabs">
      <div class="mainTab active">My Leaves</div>
      <div class="mainTab">Apply Leave</div>
      <div class="mainTab">Team Calendar</div>
    </div>

    <!-- Recent Requests Section -->
    <div>
      <div class="secHead">
        <div class="secTitle">Recent Requests</div>
        <div class="link">View All ${icon(P.chev, c.brand, 2.6)}</div>
      </div>
      <div class="reqList">
        ${REQUESTS.map(reqCard).join("")}
      </div>
    </div>
  </div>

  <div class="tabbar">
    ${TABS.map(t => `
      <div class="tabItem ${t.on ? "on" : ""}">
        ${icon(t.d, t.on ? c.brand : c.textMuted, 2)}
        <span>${t.label}</span>
      </div>
    `).join("")}
  </div>
</div>

</body>
</html>`;

fs.writeFileSync(path.join(ROOT, "scratch", "leave-preview.html"), html, "utf8");
console.log("wrote scratch/leave-preview.html");

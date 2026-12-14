import { useEffect, useMemo, useState } from "react";
import { useJson } from "../explorer/PlayerTabs.jsx";
import { big } from "../explorer/format.js";
import { useHashParam } from "../nav.js";

// #/brackets[?id=<saved bracket>]  Season bracket war game: 10 attacking v 10 defending alliances at the season
// event times (Wednesday buildings only, Saturday open PvP, both 12:00 server time). Admin only (an attack plan).
const N = 10;
const empty = () => Array(N).fill("");
const label = (a) => `${a.tag} (#${a.server})`;
const pct = (p) => (p == null ? "–" : `${Math.round(p * 100)}%`);
const tone = (p) => (p == null ? undefined : { background: p >= 0.6 ? "rgba(25,158,112,0.22)" : p >= 0.4 ? "rgba(201,133,0,0.22)" : "rgba(217,89,38,0.20)" });

/** Event dates (Wed / Sat) between from and to, as yyyy-mm-dd with the weekday. */
function eventDates(from, to) {
  if (!from || !to || from > to) return [];
  const out = [];
  for (let d = new Date(`${from}T00:00:00Z`); d <= new Date(`${to}T00:00:00Z`) && out.length < 60; d.setUTCDate(d.getUTCDate() + 1)) {
    const w = d.getUTCDay();
    if (w === 3 || w === 6) out.push({ date: d.toISOString().slice(0, 10), day: w === 3 ? "Wednesday" : "Saturday" });
  }
  return out;
}

export default function Brackets() {
  const saved = useSavedList();
  const [idQ, setIdQ] = useHashParam("id", "");
  const [name, setName] = useState("");
  const [cfg, setCfg] = useState("");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [att, setAtt] = useState(empty());
  const [def, setDef] = useState(empty());
  const [known, setKnown] = useState({});   // id -> {id, tag, server} for every alliance named on either side
  const [steep, setSteep] = useState(2);
  const [slots, setSlots] = useState(100);
  const [result, setResult] = useState(null);
  const [busy, setBusy] = useState("");
  const [msg, setMsg] = useState("");

  const groups = useJson("/api/x/season-groups?lo=1957&hi=2020");
  const cfgs = Array.isArray(groups) ? [...new Map(groups.map((r) => [r.cfg, r])).values()].sort((a, b) => b.cfg - a.cfg) : [];
  const pool = useJson(`/api/brackets/alliances${cfg ? `?cfg=${cfg}` : ""}`);
  const list = Array.isArray(pool) ? pool : [];
  const byLabel = useMemo(() => Object.fromEntries(list.map((a) => [label(a), a])), [list]);

  // Load a saved bracket when ?id= points at one.
  useEffect(() => {
    const b = saved.list.find((x) => String(x.id) === idQ);
    if (!b) return;
    const a = JSON.parse(b.attackers || "[]"), d = JSON.parse(b.defenders || "[]");
    const k = {};
    [...a, ...d].forEach((s) => { k[s.Id ?? s.id] = { id: s.Id ?? s.id, tag: s.Tag ?? s.tag, server: s.Server ?? s.server }; });
    const fill = (xs) => [...xs.map((s) => label(k[s.Id ?? s.id])), ...empty()].slice(0, N);
    setName(b.name); setCfg(b.cfg ? String(b.cfg) : ""); setFrom(b.from || ""); setTo(b.to || "");
    setKnown(k); setAtt(fill(a)); setDef(fill(d)); setResult(null); setMsg("");
  }, [idQ, saved.list]);

  // Typed text -> an alliance: an exact "TAG (#server)" pick, else a tag that is unique in the list.
  const resolve = (text) => {
    const t = text.trim();
    if (!t) return null;
    if (byLabel[t]) return byLabel[t];
    const k = Object.values(known).find((a) => label(a) === t);
    if (k) return k;
    const same = list.filter((a) => a.tag.toLowerCase() === t.toLowerCase());
    return same.length === 1 ? same[0] : null;
  };
  const sideOf = (xs) => xs.map(resolve);
  const A = sideOf(att), D = sideOf(def);
  const unknown = [...att, ...def].filter((t, i) => t.trim() && !(i < N ? A[i] : D[i - N]));
  const ids = (xs) => xs.filter(Boolean).map((a) => a.id);
  const tagOf = (id) => [...A, ...D].find((a) => a && a.id === id)?.tag || id.slice(0, 6);

  const save = async (asNew) => {
    setBusy("save"); setMsg("");
    const side = (xs) => xs.filter(Boolean).map((a) => ({ Id: a.id, Tag: a.tag, Server: Number(a.server) }));
    const body = { id: asNew || !idQ ? null : Number(idQ), name, cfg: cfg ? Number(cfg) : null, attackers: side(A), defenders: side(D), from, to };
    const r = await fetch("/api/brackets", { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
    const j = await r.json().catch(() => ({}));
    setBusy("");
    if (!r.ok) { setMsg(j.error || `Save failed (${r.status})`); return; }
    await saved.reload(); setIdQ(String(j.id)); setMsg("Saved.");
  };
  const remove = async () => {
    if (!idQ || !window.confirm(`Delete the saved bracket "${name}"?`)) return;
    await fetch(`/api/brackets/${idQ}`, { method: "DELETE" });
    await saved.reload(); setIdQ(""); setName(""); setAtt(empty()); setDef(empty()); setResult(null);
  };
  const run = async () => {
    setBusy("run"); setMsg(""); setResult(null);
    const r = await fetch("/api/brackets/wargame", { method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ attackers: ids(A), defenders: ids(D), steep, slots, cfg: cfg ? Number(cfg) : null }) });
    const j = await r.json().catch(() => ({}));
    setBusy("");
    if (!r.ok) { setMsg(j.error || `War game failed (${r.status})`); return; }
    setResult(j);
  };

  const dates = eventDates(from, to);
  const shownDays = dates.length ? new Set(dates.map((d) => d.day)) : new Set(["Wednesday", "Saturday"]);

  return (
    <div>
      <div className="card">
        <h2>Season bracket war game</h2>
        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", alignItems: "center" }}>
          <label>Saved{" "}
            <select value={idQ} onChange={(e) => setIdQ(e.target.value)}>
              <option value="">new bracket</option>
              {saved.list.map((b) => <option key={b.id} value={b.id}>{b.name}{b.from ? ` (${b.from}${b.to && b.to !== b.from ? ` to ${b.to}` : ""})` : ""}</option>)}
            </select>
          </label>
          <label>Name <input value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Week 4 bracket" /></label>
          <label>From <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
          <label>To <input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></label>
          <label>Alliances from{" "}
            <select value={cfg} onChange={(e) => setCfg(e.target.value)}>
              <option value="">every tracked server</option>
              {cfgs.map((r) => <option key={r.cfg} value={r.cfg}>{r.season ? `S${r.season} ` : ""}group {r.cfg}</option>)}
            </select>
          </label>
        </div>
        {dates.length > 0 && <p className="small muted">Events in these dates: {dates.map((d) => `${d.day.slice(0, 3)} ${d.date}`).join(", ")}.</p>}
        <datalist id="bracket-alliances">{list.map((a) => <option key={a.id} value={label(a)}>{`${a.members} members · ${big(a.hero)} hero`}</option>)}</datalist>
        <div style={{ display: "flex", gap: 24, flexWrap: "wrap", marginTop: 8 }}>
          <SideInputs title="Attackers (us)" values={att} set={setAtt} resolved={A} />
          <SideInputs title="Defenders" values={def} set={setDef} resolved={D} />
        </div>
        {unknown.length > 0 && <p className="err small">Not recognised: {unknown.join(", ")} - pick from the list (it shows {cfg ? `group ${cfg}` : "every tracked server"}).</p>}
        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", alignItems: "center", marginTop: 8 }}>
          <button onClick={() => save(false)} disabled={busy !== "" || !name.trim()}>{idQ ? "Save" : "Save bracket"}</button>
          {idQ && <button onClick={() => save(true)} disabled={busy !== "" || !name.trim()}>Save as new</button>}
          {idQ && <button onClick={remove} disabled={busy !== ""}>Delete</button>}
          <span style={{ width: 16 }} />
          <label>Big-player weight{" "}
            <select value={steep} onChange={(e) => setSteep(Number(e.target.value))}>
              <option value={1.5}>low (1.5)</option><option value={2}>normal (2, square law)</option><option value={3}>high (3)</option><option value={4}>very high (4)</option>
            </select>
          </label>
          <label>Building slots{" "}
            <select value={slots} onChange={(e) => setSlots(Number(e.target.value))}>
              <option value={100}>100 (main building)</option><option value={20}>20 (secondary)</option>
            </select>
          </label>
          <button className="primary" onClick={run} disabled={busy !== "" || !ids(A).length || !ids(D).length}>{busy === "run" ? "Running…" : "War game it"}</button>
          {msg && <span className="small">{msg}</span>}
        </div>
      </div>

      {result && result.days.filter((d) => shownDays.has(d.day)).map((d) => (
        <DayResult key={d.day} d={d} tagOf={tagOf} dates={dates.filter((x) => x.day === d.day).map((x) => x.date)} events={result.events?.[d.day]} since={result.since} hour={result.eventHour} />
      ))}
      {result && <Model steep={result.steep} slots={result.slots} since={result.since} seasonStart={result.seasonStart} />}
    </div>
  );
}

function useSavedList() {
  const [list, setList] = useState([]);
  const reload = async () => {
    const r = await fetch("/api/brackets");
    if (r.ok) setList(await r.json());
  };
  useEffect(() => { reload(); }, []);
  return { list, reload };
}

function SideInputs({ title, values, set, resolved }) {
  return (
    <div>
      <h3>{title}</h3>
      {values.map((v, i) => (
        <div key={i} style={{ display: "flex", gap: 6, alignItems: "center", margin: "2px 0" }}>
          <span className="muted mono" style={{ width: 22, textAlign: "right" }}>{i + 1}</span>
          <input list="bracket-alliances" value={v} style={{ width: 200 }} placeholder="alliance tag"
            onChange={(e) => set(values.map((x, j) => (j === i ? e.target.value : x)))} />
          <span className="small">{v.trim() ? (resolved[i] ? "✓" : "?") : ""}</span>
        </div>
      ))}
    </div>
  );
}

/** One event weekday: every attacker against every defender. */
function DayResult({ d, tagOf, dates, events, since, hour }) {
  const sat = d.openPvp;
  const best = (row) => row.reduce((b, c, j) => (c.attack > (b?.p ?? -1) ? { j, p: c.attack } : b), null);
  const col = (j) => d.grid.map((row) => row[j].attack);
  const sumA = Object.fromEntries(d.attackers.map((s) => [s.id, s]));
  return (
    <div className="card">
      <h2>{d.day} {String(hour).padStart(2, "0")}:00 - {sat ? "open PvP" : "buildings only"}</h2>
      <p className="small muted">
        {dates.length ? `These dates: ${dates.join(", ")} (the dates pick which days show; attendance is always each player's record so far). ` : ""}
        {events ? <>Attendance from {events} {d.day}{events === 1 ? "" : "s"} since {since}.</> : <span className="err">No {d.day} event since {since} has readings on this copy, so attendance is unknown and every chance shows as even.</span>}
        Big number: chance our alliance wins the attack on that defender (its 10 strongest who turn up against their 20, big players
        counting extra). Small: chance the full building siege clears their garrison{sat ? ", then the open-fight chance" : ""}.
        Green 60%+, amber 40-60%, red under 40%.
      </p>
      <div style={{ overflowX: "auto" }}>
        <table className="small">
          <thead>
            <tr>
              <th>attacker</th><th className="num">on</th><th className="num">top player on</th>
              {d.defenders.map((s) => <th key={s.id} className="num" title={`${s.members} members, ~${s.on} on`}>{tagOf(s.id)}</th>)}
              <th>best target</th>
            </tr>
          </thead>
          <tbody>
            {d.grid.map((row, i) => {
              const a = d.attackers[i], b = best(row);
              return (
                <tr key={a.id}>
                  <td><b>{tagOf(a.id)}</b></td>
                  <td className="num">{a.on}</td>
                  <td className="num">{big(sumA[a.id].top1On)}</td>
                  {row.map((c, j) => (
                    <td key={j} className="num" style={tone(c.attack)} title={`siege ${pct(c.breaks)}${sat ? `, open fight ${pct(c.open)}` : ""}`}>
                      <b>{pct(c.attack)}</b><div className="muted" style={{ fontSize: "0.8em" }}>siege {pct(c.breaks)}{sat && <> · open {pct(c.open)}</>}</div>
                    </td>
                  ))}
                  <td>{b ? `${tagOf(d.defenders[b.j].id)} (${pct(b.p)})` : "–"}</td>
                </tr>
              );
            })}
          </tbody>
          <tfoot>
            <tr>
              <td colSpan={3} className="muted">attackers who clear it (50%+)</td>
              {d.defenders.map((s, j) => <td key={s.id} className="num">{col(j).filter((p) => p >= 0.5).length}</td>)}
              <td />
            </tr>
          </tfoot>
        </table>
      </div>
      <div style={{ display: "flex", gap: 24, flexWrap: "wrap", marginTop: 8 }}>
        <SideTable title="Attackers" rows={d.attackers} tagOf={tagOf} />
        <SideTable title="Defenders" rows={d.defenders} tagOf={tagOf} />
      </div>
    </div>
  );
}

function SideTable({ title, rows, tagOf }) {
  return (
    <table className="small">
      <thead><tr><th>{title}</th><th className="num">members</th><th className="num">expected on</th><th className="num">strongest</th><th className="num">top 1 on</th><th className="num">top 5 on</th><th className="num">top 30 on</th></tr></thead>
      <tbody>
        {rows.map((s) => (
          <tr key={s.id}><td>{tagOf(s.id)}</td><td className="num">{s.members}</td><td className="num">{s.on}</td>
            <td className="num">{big(s.top1)}</td><td className="num">{big(s.top1On)}</td><td className="num">{big(s.top5On)}</td><td className="num">{big(s.top30On)}</td></tr>
        ))}
      </tbody>
    </table>
  );
}

function Model({ steep, slots, since, seasonStart }) {
  return (
    <div className="card">
      <h2>How this is worked out</h2>
      <p className="small">
        Every current member counts by estimated hero power. Who turns up is their own record at past events: the share of the Wednesdays (or
        Saturdays) since {since}{seasonStart ? " (season start)" : " (no group picked, so the last 8 weeks)"} on which they were in the game in the 12:00 hour (11:00 or 13:00 counts half) - a login only counts when their power or kills went
        up (losses alone move the game's last-seen too), donations and chat always count. Event days we have no readings for are left out.
        In the siege number only, a defender who is not on can still have a squad in the building from before (their general activity decides that).
      </p>
      <p className="small">
        Attack chance (the big number): each player counts as attendance x hero power to the power {steep} (the big-player weight; 2 = square law,
        one player twice as strong is worth four), so one huge player can carry an attack. Our 10 strongest who turn up (the rallies) against the
        defender's 20 strongest at half weight (a deeper garrison) - the War game's attack rule. Siege (small number): a step-by-step simulation of
        the building ({slots} slots, one squad each, attackers in three waves, defenders who are on refill); it caps a march at five squads, so it
        does NOT reward a big player the way the attack chance does - read it as "can the whole alliance grind the garrison down". Saturday adds the
        open fight: everyone who turns up, big players weighted the same way.
      </p>
      <p className="small muted">A heuristic from hero power and attendance. It cannot see troop tiers, gear, hero counters, buffs, rally leaders or tactics.</p>
    </div>
  );
}


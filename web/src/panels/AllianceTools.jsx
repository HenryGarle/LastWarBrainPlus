import { useState } from "react";
import { useJson } from "../explorer/PlayerTabs.jsx";
import { ago, big } from "../explorer/format.js";
import { PlayerLink, ServerLink, Tag } from "../explorer/bits.jsx";
import { useHashParam } from "../nav.js";

// #/tools?al=<allianceId>&n=<count>  Alliance Tools (admin only). For now: pick N members of an alliance at random.
const label = (a) => `${a.tag} (#${a.server})`;

/** A fair random pick of n from list (Fisher-Yates on the browser's crypto random numbers). */
function pick(list, n) {
  const a = [...list];
  for (let i = a.length - 1; i > 0; i--) {
    const j = crypto.getRandomValues(new Uint32Array(1))[0] % (i + 1);
    [a[i], a[j]] = [a[j], a[i]];
  }
  return a.slice(0, Math.max(0, n));
}

export default function AllianceTools() {
  const pool = useJson("/api/brackets/alliances");
  const list = Array.isArray(pool) ? pool : [];
  const [alQ, setAl] = useHashParam("al", "");
  const [nQ, setN] = useHashParam("n", "5");
  const [text, setText] = useState(null);
  const chosen = list.find((a) => a.id === alQ);
  const roster = useJson(alQ ? `/api/tools/roster?alliance=${encodeURIComponent(alQ)}` : null);
  const members = Array.isArray(roster) ? roster : [];
  const n = Math.max(1, Number(nQ) || 1);
  const [picked, setPicked] = useState(null);
  const [rolls, setRolls] = useState(0);

  const choose = (v) => {
    setText(v);
    const a = list.find((x) => label(x) === v.trim()) || (list.filter((x) => x.tag.toLowerCase() === v.trim().toLowerCase()).length === 1 ? list.find((x) => x.tag.toLowerCase() === v.trim().toLowerCase()) : null);
    if (a && a.id !== alQ) { setAl(a.id); setPicked(null); setRolls(0); }
  };
  const roll = () => { setPicked(pick(members, n)); setRolls((r) => r + 1); };

  return (
    <div>
      <div className="card">
        <h2>Alliance tools - random pick</h2>
        <div style={{ display: "flex", gap: 12, flexWrap: "wrap", alignItems: "center" }}>
          <label>Alliance{" "}
            <input list="tools-alliances" value={text ?? (chosen ? label(chosen) : "")} onChange={(e) => choose(e.target.value)} placeholder="alliance tag" style={{ width: 200 }} />
          </label>
          <datalist id="tools-alliances">{list.map((a) => <option key={a.id} value={label(a)}>{`${a.members} members`}</option>)}</datalist>
          <label>How many{" "}
            <input type="number" min={1} max={100} value={nQ} onChange={(e) => setN(e.target.value)} style={{ width: 70 }} />
          </label>
          <button className="primary" onClick={roll} disabled={!members.length}>{picked ? "Re-roll" : "Roll"}</button>
          {chosen && <span className="small muted"><Tag id={chosen.id} tag={chosen.tag} /> · {roster ? `${members.length} current members` : "loading members…"}</span>}
        </div>
        {!pool && <p className="small muted">Loading alliances…</p>}
        {members.length > 0 && n > members.length && <p className="small muted">Only {members.length} members - everyone is picked.</p>}
      </div>

      {picked && (
        <div className="card">
          <h2>Picked {picked.length} of {members.length} <span className="small muted">(roll {rolls})</span></h2>
          <table className="small">
            <thead><tr><th>#</th><th>player</th><th>server</th><th className="num">hero power</th><th className="num">HQ</th><th>last in game</th></tr></thead>
            <tbody>
              {picked.map((p, i) => (
                <tr key={p.uid}>
                  <td className="num">{i + 1}</td>
                  <td><PlayerLink uid={p.uid} name={p.name} /></td>
                  <td><ServerLink id={p.server} /></td>
                  <td className="num" title={p.heroSource === "board" ? "from the hero board" : "estimated"}>{p.heroSource === "board" ? "" : "≈"}{big(p.hero)}</td>
                  <td className="num">{p.level || "–"}</td>
                  <td className="muted">{p.lastActive ? ago(p.lastActive) : "–"}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p className="small muted">Every current member has the same chance on every roll; nothing is remembered between rolls yet.</p>
        </div>
      )}

      {members.length > 0 && <Export members={members} />}
    </div>
  );
}

/** Every current member as tab-separated rows: pasted into Excel it fills one column per field. */
function Export({ members }) {
  const [header, setHeader] = useState(true);
  const [copied, setCopied] = useState(false);
  const clean = (v) => String(v ?? "").replace(/[\t\r\n]+/g, " ");
  const rows = members.map((p) => [p.name, p.uid, p.server, p.hero, p.heroSource ?? "", p.power, p.level ?? "", p.lastActive ? String(p.lastActive).slice(0, 16).replace("T", " ") : ""].map(clean).join("\t"));
  const text = [...(header ? ["Name\tUID\tServer\tHero power\tHero source\tPower\tHQ\tLast in game (UTC)"] : []), ...rows].join("\n");
  const copy = async () => { try { await navigator.clipboard.writeText(text); setCopied(true); setTimeout(() => setCopied(false), 2000); } catch { /* select the box and copy by hand */ } };
  return (
    <div className="card">
      <h2>Export members ({members.length})</h2>
      <div style={{ display: "flex", gap: 12, alignItems: "center", marginBottom: 6 }}>
        <label><input type="checkbox" checked={header} onChange={(e) => setHeader(e.target.checked)} /> Include header row</label>
        <button onClick={copy}>{copied ? "Copied" : "Copy"}</button>
        <span className="small muted">Paste into Excel: each field lands in its own column. Untick the header to paste over existing rows.</span>
      </div>
      <textarea readOnly value={text} rows={12} style={{ width: "100%", fontFamily: "monospace", fontSize: "0.85em" }} onFocus={(e) => e.target.select()} />
    </div>
  );
}

import { byId, el, feedback, identity, json, mountPipelineProgress } from "./common.js";

const pieces = new Map();
const form = byId("take");
const selection = byId("piece");
const quick = byId("quick");
const barRange = byId("bar-range");
const status = byId("status");

function dropzone(id) {
  const input = byId(id);
  const box = byId(`${id}-drop`);
  const name = el("small", "");
  box.append(name);
  let files = [];
  function choose(list) {
    files = [...list];
    name.textContent = files.map(file => file.name).join(", ");
  }
  input.onchange = () => choose(input.files);
  box.ondragover = event => { event.preventDefault(); box.classList.add("active"); };
  box.ondragleave = () => box.classList.remove("active");
  box.ondrop = event => {
    event.preventDefault();
    box.classList.remove("active");
    input.value = "";
    choose(input.multiple ? event.dataTransfer.files : [...event.dataTransfer.files].slice(0, 1));
  };
  return () => files;
}
const video = dropzone("video");
const score = dropzone("score");

function attached(piece) {
  return Object.keys(piece?.artifacts ?? {}).some(key => key === "reference/score_pdf" || key.startsWith("reference/score_photos/"));
}

function syncForm() {
  const existing = pieces.get(selection.value);
  byId("new-piece").hidden = !!existing;
  byId("title").required = !existing;
  byId("instrument-label").hidden = !!existing;
  byId("instrument").disabled = !!existing;
  byId("score-drop").hidden = quick.checked || attached(existing);
  byId("existing-score").hidden = quick.checked || !attached(existing);
  barRange.hidden = barRange.disabled = quick.checked;
  byId("quick-badge").hidden = !quick.checked;
}
selection.onchange = quick.onchange = syncForm;
syncForm();

async function loadLibrary() {
  const recent = byId("recent");
  const entries = await json("/masterclasses");
  recent.replaceChildren();
  for (const piece of entries) {
    const id = piece.masterclass.masterclass_id;
    pieces.set(id, piece);
    selection.append(el("option", [piece.piece_name, piece.movement].filter(Boolean).join(" · "), { value: id }));
  }
  const cards = await Promise.all(entries.slice(0, 6).map(recentPiece));
  recent.append(...cards);
  if (!cards.length) recent.textContent = "Your uploads will appear here.";
}

async function recentPiece(piece) {
  const entry = el("article", null, { class: "record" });
  entry.append(el("h3", piece.piece_name));
  const takes = await json(`/masterclasses/${encodeURIComponent(piece.masterclass.masterclass_id)}/lessons`);
  for (const take of takes.slice(0, 3)) {
    const id = encodeURIComponent(take.session.session_id);
    const state = take.state === "ready" ? "ready"
      : ["failed", "cancelled"].includes(take.state) ? "failed" : "processing";
    const row = el("p", null, { class: "row" });
    row.append(el("a", new Date(take.created_at).toLocaleDateString(), { href: `/lessons/${id}/player` }),
      el("span", take.state.replaceAll("_", " "), { class: `badge ${state}` }));
    entry.append(row);
  }
  return entry;
}

form.onsubmit = async event => {
  event.preventDefault();
  const data = new FormData(form);
  if (!video().length) return feedback(status, "Choose a video recording.", true);
  data.append("video", video()[0]);
  if (!byId("score-drop").hidden) score().forEach(file => data.append("score", file));
  byId("submit").disabled = true;
  const progress = byId("progress");
  progress.hidden = true;
  feedback(status, "Uploading your take…");
  try {
    const take = await json("/api/takes", { method: "POST", body: data });
    feedback(status, "");
    mountPipelineProgress(progress, {
      sessionId: take.session_id,
      eventsUrl: take.events_url,
      onReady: () => location.assign(take.player_url),
      onFailed: message => {
        feedback(status, message, true);
        byId("submit").disabled = false;
      }
    });
  } catch (error) {
    feedback(status, error.message, true);
    byId("submit").disabled = false;
  }
};

if (await identity(byId("identity"))) loadLibrary().catch(error => feedback(status, error.message, true));

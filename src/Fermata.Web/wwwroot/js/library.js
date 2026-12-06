import { byId, el, feedback, identity, json } from "./ui.js";

const filters = byId("filters");
const status = byId("status");
const instrument = byId("instrument");
const grid = byId("lessons");
const cards = new Map();
const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
const instrumentName = value => value.replaceAll("_", " ").replace(/^./, first => first.toUpperCase());
let debounce, poll, request;

function badge(lesson) {
  switch (lesson.status_bucket) {
    case "ready": return "Ready";
    case "processing": return lesson.current_stage ? `Processing ${lesson.progress_percent}%` : "Queued";
    default: return lesson.state === "failed" ? "Failed" : "Interrupted";
  }
}

function renderCard(lesson) {
  const id = lesson.session_id;
  if (!cards.has(id)) {
    const article = el("article", null, { class: "panel lesson-tile" });
    const link = el("a", null, { href: lesson.player_url });
    const heading = el("h2");
    const details = el("p", null, { class: "muted" });
    const progress = el("p");
    heading.append(link);
    article.append(heading, details, progress);
    cards.set(id, { article, link, details, progress });
  }
  const card = cards.get(id);
  const title = lesson.piece_name || "Untitled lesson";
  if (card.link.textContent !== title) card.link.textContent = title;
  card.details.textContent = [
    lesson.movement, lesson.instrument && instrumentName(lesson.instrument),
    lesson.has_score ? "With score" : "Quick Take", date.format(new Date(lesson.created_at))
  ].filter(Boolean).join(" · ");
  const detail = lesson.error_message ?? (lesson.status_bucket === "processing" ? lesson.current_stage_label : null);
  card.progress.replaceChildren(el("span", badge(lesson), { class: `badge ${lesson.status_bucket}` }));
  if (lesson.visibility === "unlisted" || lesson.visibility === "community")
    card.progress.append(el("span", lesson.visibility === "unlisted" ? "Unlisted" : "Community", { class: "badge visibility" }));
  if (detail) card.progress.append(el("small", detail));
  return card.article;
}

function render({ total_count, items }) {
  const visible = new Set(items.map(item => item.session_id));
  for (const [id, { article }] of cards)
    if (!visible.has(id)) {
      article.remove();
      cards.delete(id);
    }
  items.forEach((item, index) => {
    const card = renderCard(item);
    const atIndex = grid.children[index];
    if (card !== atIndex) grid.insertBefore(card, atIndex ?? null);
  });
  byId("empty").hidden = total_count !== 0;
  feedback(status, total_count && !items.length ? "No lessons match these filters." : "");
}

function updateInstruments(items) {
  const values = new Set(items.map(item => item.instrument?.toLowerCase()).filter(Boolean));
  instrument.querySelectorAll("option[value]:not([value=''])").forEach(option => option.remove());
  for (const value of [...values].sort((a, b) => a.localeCompare(b)))
    instrument.append(el("option", instrumentName(value), { value }));
}

async function refresh() {
  clearTimeout(poll);
  request?.abort();
  const controller = new AbortController();
  request = controller;
  const params = new URLSearchParams(new FormData(filters));
  const unfiltered = !params.get("q").trim() && !params.get("instrument") && params.get("state") === "all";
  try {
    const response = await json(`/api/lessons?${params}`, { signal: controller.signal });
    if (controller.signal.aborted) return;
    if (unfiltered) updateInstruments(response.items);
    render(response);
    if (response.active_count && !document.hidden) poll = setTimeout(refresh, 3000);
  } catch (error) {
    if (controller.signal.aborted) return;
    feedback(status, `Could not refresh lessons: ${error.message}`, true);
    if (error.status !== 401 && !document.hidden) poll = setTimeout(refresh, 5000);
  }
}

if (await identity(byId("identity"))) {
  feedback(status, "Loading lessons…");
  await refresh();
  filters.hidden = false;
  filters.addEventListener("input", event => {
    clearTimeout(debounce);
    clearTimeout(poll);
    request?.abort();
    if (event.target.name === "q") debounce = setTimeout(refresh, 250);
    else refresh();
  });
  filters.addEventListener("submit", event => {
    event.preventDefault();
    clearTimeout(debounce);
    refresh();
  });
  document.addEventListener("visibilitychange", () => {
    clearTimeout(debounce);
    clearTimeout(poll);
    if (document.hidden) request?.abort();
    else refresh();
  });
  window.addEventListener("pageshow", event => { if (event.persisted) refresh(); });
} else {
  feedback(status, "Sign in to see your lessons and start a new take.");
}

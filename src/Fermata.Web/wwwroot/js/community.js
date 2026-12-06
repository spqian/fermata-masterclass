import { byId, el, feedback, identity, json } from "./ui.js";
import { sharePath } from "./lesson-source.js";

const filters = byId("filters");
const grid = byId("lessons");
const status = byId("status");
const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
let debounce, request;

function card(lesson) {
  const link = el("a", null, { class: "panel community-card", href: sharePath(lesson.share_token) });
  const instrument = lesson.instrument?.replaceAll("_", " ");
  const count = lesson.peer_comment_count;
  const details = el("div", null, { class: "row muted" });
  details.append(el("time", date.format(new Date(lesson.published_at)), { datetime: lesson.published_at }),
    el("span", lesson.has_score ? "With score" : "Quick Take", { class: "badge" }),
    el("span", `${count} ${count === 1 ? "critique" : "critiques"}`));
  link.append(el("h2", lesson.piece_name || "Untitled lesson"),
    el("p", [lesson.movement, instrument, `Shared by ${lesson.owner_display_name}`].filter(Boolean).join(" · "), { class: "muted" }));
  if (lesson.summary_snippet) link.append(el("p", lesson.summary_snippet));
  link.append(details);
  return link;
}

async function refresh() {
  request?.abort();
  const controller = new AbortController();
  request = controller;
  const params = new URLSearchParams(new FormData(filters));
  params.set("q", params.get("q").trim());
  try {
    const lessons = await json(`/api/community?${params}`, { signal: controller.signal });
    if (controller.signal.aborted) return;
    filters.hidden = false;
    grid.replaceChildren(...lessons.map(card));
    grid.hidden = !lessons.length;
    const filtered = params.get("q") || params.get("instrument");
    feedback(status, lessons.length ? "" : filtered ? "No shared lessons match these filters." : "No lessons have been shared to Community yet.");
    status.hidden = !!lessons.length;
  } catch (error) {
    if (controller.signal.aborted) return;
    grid.hidden = true;
    filters.hidden = error.status === 401;
    status.hidden = false;
    feedback(status, error.status === 401 ? "Sign in to browse Community lessons." : error.message, error.status !== 401);
  }
}

await Promise.all([identity(byId("identity")), refresh()]);
filters.addEventListener("input", event => {
  clearTimeout(debounce);
  request?.abort();
  if (event.target.name === "q") debounce = setTimeout(refresh, 250);
  else refresh();
});
filters.addEventListener("submit", event => {
  event.preventDefault();
  clearTimeout(debounce);
  refresh();
});

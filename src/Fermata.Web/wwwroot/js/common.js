export const byId = id => document.getElementById(id);

export async function request(url, options) {
  const response = await fetch(url, options);
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    throw Object.assign(new Error(body.detail ?? `Request failed (${response.status}).`), { status: response.status });
  }
  return response;
}

export async function json(url, options) {
  return (await request(url, options)).json();
}

export function body(method, value) {
  return { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(value) };
}

export function el(tag, text, attrs = {}) {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  for (const [name, value] of Object.entries(attrs)) node.setAttribute(name, value);
  return node;
}

export function feedback(node, message, error = false) {
  node.textContent = message;
  node.classList.toggle("error", error);
}

const lessonStages = [
  ["Prepare media and score", "media_ingest", "score_prep"],
  ["Match performance to score", "audio_truth"],
  ["Measure intonation, rhythm and voicing", "intonation", "rhythm", "voicing"],
  ["Build the score follower", "score_map"],
  ["Get teacher feedback", "agentic_teacher"],
  ["Finalize lesson", "ready"]
];
const stageDisplay = {
  pending: ["·", "Pending"], running: ["", "Running"], completed: ["✓", "Completed"],
  skipped: ["—", "Skipped"], failed: ["✗", "Failed"]
};
const isDone = state => state === "completed" || state === "skipped";

function createProgressView(container, stages) {
  const heading = el("div", null, { class: "progress-header" });
  const percent = el("span", "0%");
  const elapsed = el("span", "0:00", { "aria-label": "Elapsed time: 0:00" });
  const stats = el("div", null, { class: "progress-stats" });
  stats.append(percent, elapsed);
  heading.append(el("h2", "Preparing your lesson", { id: "progress-title" }), stats);

  const bar = el("div", null, {
    class: "progress-bar-shell", role: "progressbar", "aria-label": "Lesson progress",
    "aria-valuemin": "0", "aria-valuemax": "100", "aria-valuenow": "0"
  });
  const fill = el("div", null, { class: "progress-bar-fill" });
  bar.append(fill);
  const stack = el("ul", null, { class: "progress-stack", "aria-live": "polite", role: "list" });
  const rows = stages.map(([label, ...keys]) => {
    const node = el("li");
    const icon = el("span", null, { "aria-hidden": "true" });
    const meta = el("span", null, { class: "meta" });
    const detail = el("span", null, { class: "detail" });
    const title = el("span", label, { class: "label" });
    title.append(detail);
    node.append(icon, title, meta);
    stack.append(node);
    return { keys, node, icon, meta, detail };
  });
  const note = el("p", null, { class: "muted", role: "status", hidden: "" });
  const stageKeys = stages.flatMap(([, ...keys]) => keys);
  container.replaceChildren(heading, bar, stack, note);
  container.hidden = false;

  return {
    render(states, messages) {
      for (const { keys, node, icon, meta, detail } of rows) {
        const parts = keys.map(key => states.get(key) ?? "pending");
        const state = ["failed", "running", "pending"].find(status => parts.includes(status))
          ?? (parts.every(status => status === "skipped") ? "skipped" : "completed");
        const message = state === "running" ? keys.map(key => messages.get(key)).filter(Boolean).join(" · ") : "";
        if (detail.textContent !== message) detail.textContent = message;
        if (node.dataset.state === state) continue;
        node.dataset.state = state;
        node.className = `status-line ${state}`;
        icon.className = state === "running" ? "icon spinner" : "icon";
        const [glyph, label] = stageDisplay[state];
        icon.textContent = glyph;
        meta.textContent = label;
      }
      const value = states.get("ready") === "completed" ? 100
        : Math.round(100 * stageKeys.filter(key => isDone(states.get(key))).length / stageKeys.length);
      percent.textContent = fill.style.width = `${value}%`;
      bar.setAttribute("aria-valuenow", value);
    },
    tick(seconds) {
      const time = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
      elapsed.textContent = time;
      elapsed.setAttribute("aria-label", `Elapsed time: ${time}`);
    },
    connection(message) {
      note.textContent = message;
      note.hidden = !message;
    }
  };
}

export function mountPipelineProgress(container, { sessionId, eventsUrl, session, onReady, onFailed }) {
  const view = createProgressView(container, lessonStages);
  const states = new Map();
  const messages = new Map();
  let started = Date.now();
  let closed = false, connected = false, checking = false, stream, clock, poll;
  const tick = () => view.tick(Math.max(0, Math.floor((Date.now() - started) / 1000)));

  function record(stage, status, message) {
    // A snapshot may be ahead of the live feed's replay.
    const current = states.get(stage);
    if (isDone(current) || current === "failed" || !Object.hasOwn(stageDisplay, status)) return;
    if (status !== "pending" || !current) states.set(stage, status);
    if (status === "running" && typeof message === "string" && message.trim())
      messages.set(stage, message.trim());
    else if (isDone(status) || status === "failed") messages.delete(stage);
  }

  function finish(state, message) {
    record("ready", state);
    if (state === "failed")
      for (const [stage, status] of states)
        if (status === "running") record(stage, "failed");
    view.render(states, messages);
    tick();
    closed = true;
    stream?.close();
    clearInterval(clock);
    clearInterval(poll);
    container.classList.remove("active");
    view.connection("");
    if (state === "completed") onReady();
    else onFailed(message ?? "Processing was interrupted.");
  }

  function seed(snapshot) {
    for (const [key, state] of Object.entries(snapshot.metadata ?? {}))
      if (key.endsWith("_state") && key !== "ready_state") record(key.slice(0, -6), state);
    if (snapshot.state === "ready") finish("completed");
    else if (snapshot.state === "failed" || snapshot.state === "cancelled")
      finish("failed", snapshot.errors?.at(-1)?.error);
    else view.render(states, messages);
  }

  async function checkSession() {
    if (closed || checking) return;
    checking = true;
    try {
      const snapshot = await json(`/sessions/${encodeURIComponent(sessionId)}`);
      if (!closed) seed(snapshot);
    } catch (error) {
      if (!closed && [401, 403, 404].includes(error.status)) finish("failed", error.message);
    } finally { checking = false; }
  }

  if (session) seed(session);
  else view.render(states, messages);
  if (closed) return;

  container.classList.add("active");
  clock = setInterval(tick, 1000);
  poll = setInterval(() => { if (!connected) checkSession(); }, 2500);
  if (typeof EventSource !== "undefined") {
    stream = new EventSource(eventsUrl);
    stream.onopen = () => {
      if (closed) return;
      connected = true;
      view.connection("");
      checkSession();
    };
    stream.onerror = () => {
      if (closed) return;
      connected = false;
      view.connection("Live updates interrupted. Checking lesson status…");
      checkSession();
    };
    stream.addEventListener("pipeline", event => {
      if (closed) return;
      let item;
      try { item = JSON.parse(event.data); } catch { return; }
      if (item.status === "running") {
        const timestamp = Date.parse(item.timestamp);
        if (Number.isFinite(timestamp)) started = Math.min(started, timestamp);
        tick();
      }
      if (item.stage === "ready") {
        if (item.status === "completed") return finish("completed");
        if (item.status === "failed" || item.status === "cancelled")
          return finish("failed", item.error?.error ?? item.message);
      }
      record(item.stage, item.status === "cancelled" ? "failed" : item.status, item.message);
      view.render(states, messages);
    });
  } else view.connection("Live updates unavailable. Checking lesson status…");
  checkSession();
}

export async function identity(status) {
  try {
    const user = await json("/auth/me");
    const logout = el("button", "Sign out", { type: "button", class: "secondary" });
    logout.onclick = async () => {
      try { await request("/auth/logout", { method: "POST" }); location.reload(); }
      catch (error) { feedback(status, error.message, true); }
    };
    status.replaceChildren(el("span", user.display_name), logout);
    return user;
  } catch (error) {
    const back = encodeURIComponent(location.pathname + location.search);
    const config = await json("/auth/config").catch(() => ({ google_enabled: true, dev_login_enabled: false }));
    const links = [];
    if (config.dev_login_enabled)
      links.push(el("a", "Dev sign in", { href: `/auth/dev-login?return_to=${back}` }));
    if (config.google_enabled || !config.dev_login_enabled)
      links.push(el("a", "Sign in with Google", { href: `/auth/login?return_to=${back}` }));
    status.replaceChildren(...links);
    return null;
  }
}

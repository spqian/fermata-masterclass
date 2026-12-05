import { byId, body, el, feedback, identity, json, mountPipelineProgress, request } from "./common.js";

const sessionId = location.pathname.split("/")[2] ?? "";
const lesson = `/lessons/${encodeURIComponent(sessionId)}`;
const video = byId("video");
const status = byId("status");
const chats = byId("conversations");
const messages = byId("messages");
const chatForm = byId("chat");
const chatStatus = byId("chat-status");
const deleteChat = byId("delete-chat");

function showTakeaway(result) {
  const takeaway = byId("takeaway");
  const { lesson: plan } = result;
  takeaway.replaceChildren(el("p", plan?.artistic_summary ?? result.summary, { class: "prose" }));
  for (const [title, lines] of [
    ["What works", plan?.what_works],
    ["What to develop", plan?.areas_to_develop?.map(area => `${area.focus} — ${area.exercise}`)],
    ["This week", plan?.this_week_practice]
  ]) {
    if (!lines?.length) continue;
    const list = el("ul");
    list.append(...lines.map(line => el("li", line)));
    takeaway.append(el("h3", title), list);
  }
  if (plan?.next_take) takeaway.append(el("h3", "Next take"), el("p", plan.next_take, { class: "prose" }));
}

function drillForm(comment) {
  const form = el("form", null, { class: "stack" });
  const label = el("label", "Try this drill · upload a short clip");
  label.append(el("input", null, { name: "file", type: "file", accept: "audio/*,video/*", required: "" }));
  const button = el("button", "Get drill feedback", { class: "secondary" });
  const output = el("p", "", { role: "status" });
  form.append(label, button, output);
  form.onsubmit = async event => {
    event.preventDefault();
    button.disabled = true;
    feedback(output, "Uploading…");
    try {
      const drill = await json(`${lesson}/comments/${encodeURIComponent(comment.id)}/practice-clip`,
        { method: "POST", body: new FormData(form) });
      location.assign(drill.page_url);
    } catch (error) {
      feedback(output, error.message, true);
      button.disabled = false;
    }
  };
  return form;
}

function showComments(comments) {
  const target = byId("comments");
  target.replaceChildren();
  for (const comment of comments) {
    const card = el("article", null, { class: "record" });
    card.append(el("h3", comment.summary), el("p", comment.text, { class: "prose" }));
    if (Number.isFinite(comment.start)) {
      const seek = el("button", `Play from ${comment.start.toFixed(1)}s`, { class: "secondary", type: "button" });
      seek.onclick = () => { video.currentTime = comment.start; video.play().catch(() => {}); };
      card.append(seek);
    }
    if (comment.id) card.append(drillForm(comment));
    target.append(card);
  }
  if (!comments.length) target.textContent = "No comments for this take.";
}

function followScore(map, prep) {
  const bars = map.bars.filter(bar => Number.isFinite(bar.start_sec)).sort((a, b) => a.start_sec - b.start_sec);
  const image = byId("score-image");
  const highlight = byId("highlight");
  const measure = byId("measure");
  const coords = [["left", "x"], ["top", "y"], ["width", "w"], ["height", "h"]];
  const firstPage = bars[0]?.page ?? prep.first_music_page ?? 1;
  let page;
  byId("score").hidden = false;
  function update() {
    const t = video.currentTime;
    const active = bars.findLastIndex((bar, i) =>
      bar.start_sec <= t && t <= (bar.end_sec ?? bars[i + 1]?.start_sec ?? Infinity));
    const index = active >= 0 ? active : bars.findLastIndex(bar => bar.start_sec <= t);
    const bar = bars[index];
    const next = bars[index + 1];
    const targetPage = bar?.page ?? firstPage;
    if (targetPage !== page) {
      image.src = `${lesson}/score-page/${targetPage}`;
      image.alt = `Score page ${targetPage}`;
      page = targetPage;
    }

    let box = bar?.bbox;
    let label = bar ? `Bar ${bar.measure} · page ${page}` : `Page ${page}${bars.length ? "" : " · score not aligned"}`;
    if (active < 0 && box && next?.bbox && bar.page === next.page && bar.system === next.system
      && bar.end_sec < t && t < next.start_sec) {
      const { x, y, w, h } = box;
      const to = next.bbox;
      const width = to.x - (x + w);
      if (width >= .01) {
        const top = Math.min(y, to.y);
        box = { x: x + w, y: top, w: width, h: Math.max(y + h, to.y + to.h) - top };
      } else {
        const progress = (t - bar.end_sec) / (next.start_sec - bar.end_sec);
        box = Object.fromEntries(coords.map(([, key]) => [key, box[key] + (to[key] - box[key]) * progress]));
      }
      label = `Between bar ${bar.measure} & ${next.measure} · page ${page}`;
    }
    measure.textContent = label;
    highlight.hidden = !box;
    if (box) for (const [style, coord] of coords)
      highlight.style[style] = `${box[coord] * 100}%`;
  }
  video.addEventListener("timeupdate", update);
  update();
}

function showTuning(data) {
  const { estimated_a4_hz: hz, events } = data;
  byId("tuning").hidden = false;
  const estimate = events.length && Number.isFinite(hz) ? `Estimated A4 · ${hz.toFixed(1)} Hz` : "No reliable tuning estimate";
  byId("a4").textContent = events.length
    ? `${estimate} · ${events.length} measured ${events.length === 1 ? "note" : "notes"}` : estimate;
  function update() {
    const note = events.find(item => item.start_sec <= video.currentTime && (item.end_sec ?? item.start_sec + .1) >= video.currentTime);
    const centered = note?.vibrato_center_cents;
    const cents = centered ?? note?.cents_vs_12_tet;
    byId("cents").textContent = Number.isFinite(cents)
      ? `${cents >= 0 ? "+" : ""}${cents.toFixed(1)} cents · ${centered != null ? "vibrato center" : "measured pitch offset"}`
      : "Play a measured note to see its cents offset.";
  }
  video.addEventListener("timeupdate", update);
  update();
}

async function optionalEvidence() {
  const optional = async path => {
    try { return await json(lesson + path); }
    catch (error) { if (error.status !== 404) throw error; return null; }
  };
  const [map, prep, tuning] = await Promise.all(["/score-map", "/score-prep", "/intonation"].map(optional));
  if (map && prep) followScore(map, prep);
  if (tuning) showTuning(tuning);
}

function addMessage(role, text) {
  const message = el("p", text, { class: "record" });
  message.prepend(el("strong", `${role === "user" ? "You" : "Teacher"}: `));
  messages.append(message);
  messages.scrollTop = messages.scrollHeight;
  return message;
}

async function listConversations(active = "") {
  const items = await json(`${lesson}/chat`);
  chats.replaceChildren(el("option", "New conversation", { value: "" }));
  for (const item of items) {
    const first = item.messages[0]?.content?.slice(0, 60) || "Practice thread";
    chats.append(el("option", first, { value: item.conversation_id }));
  }
  chats.value = active;
  deleteChat.disabled = !chats.value;
}

async function loadConversation() {
  deleteChat.disabled = !chats.value;
  const items = chats.value ? (await json(`${lesson}/chat/${encodeURIComponent(chats.value)}`)).messages : [];
  messages.replaceChildren();
  for (const item of items) addMessage(item.role, item.content);
}

async function readEvents(response, onEvent) {
  let buffer = "";
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  try {
    for (let part = await reader.read(); !part.done; part = await reader.read()) {
      buffer += part.value;
      for (let split = buffer.indexOf("\n\n"); split >= 0; split = buffer.indexOf("\n\n")) {
        const data = buffer.slice(0, split).split("\n").find(line => line.startsWith("data: "));
        buffer = buffer.slice(split + 2);
        if (data) onEvent(JSON.parse(data.slice(6)));
      }
    }
  } finally { await reader.cancel(); }
}

async function sendChat(event) {
  event.preventDefault();
  const submit = chatForm.querySelector("button");
  const message = chatForm.elements.message.value.trim();
  if (!message) return;
  submit.disabled = chats.disabled = deleteChat.disabled = true;
  feedback(chatStatus, "Waiting for your teacher…");
  addMessage("user", message);
  const answer = document.createTextNode("");
  addMessage("teacher", "").append(answer);
  try {
    const options = body("POST", { message, conversation_id: chats.value || null });
    options.headers.Accept = "text/event-stream";
    const response = await request(`${lesson}/chat`, options);
    let active = "";
    await readEvents(response, item => {
      if (item.type === "error" || item.error) throw new Error(item.error ?? "Chat failed.");
      if (item.type === "delta") answer.appendData(item.text);
      if (item.type === "done") active = item.conversation_id;
      messages.scrollTop = messages.scrollHeight;
    });
    if (!active) throw new Error("The reply was interrupted. Try again.");
    chatForm.reset();
    await listConversations(active);
    feedback(chatStatus, "");
  } catch (error) { feedback(chatStatus, error.message, true); }
  finally {
    submit.disabled = chats.disabled = false;
    deleteChat.disabled = !chats.value;
  }
}

chats.onchange = () => loadConversation().catch(error => feedback(chatStatus, error.message, true));
chatForm.onsubmit = sendChat;
deleteChat.onclick = async () => {
  if (!chats.value || !confirm("Delete this conversation?")) return;
  try {
    await request(`${lesson}/chat/${encodeURIComponent(chats.value)}`, { method: "DELETE" });
    await listConversations();
    await loadConversation();
  } catch (error) { feedback(chatStatus, error.message, true); }
};

function watchSession(session) {
  mountPipelineProgress(byId("progress"), {
    sessionId, eventsUrl: `${lesson}/events`, session,
    onReady: () => showLesson().catch(error => feedback(status, error.message, true)),
    onFailed: showRetry
  });
}

function showRetry(message) {
  feedback(status, message, true);
  const retry = el("button", "Rerun lesson", { type: "button" });
  retry.onclick = async () => {
    retry.disabled = true;
    try {
      await request(`${lesson}/rerun`, { method: "POST" });
      feedback(status, "");
      watchSession();
    } catch (error) {
      showRetry(error.message);
    }
  };
  status.append(" ", retry);
}

async function showLesson() {
  const { session } = await json(`${lesson}/manifest`);
  byId("piece").textContent = [session.repertoire, session.movement].filter(Boolean).join(" · ") || "Lesson player";
  const mode = byId("mode");
  mode.hidden = false;
  mode.textContent = session.has_score ? "Score-grounded take" : "Quick Take · no score or measured intonation";
  if (session.state !== "ready") {
    watchSession(session);
    return;
  }
  feedback(status, "");
  byId("progress").hidden = true;
  byId("lesson").hidden = false;
  video.src = `${lesson}/video`;
  const result = await json(`${lesson}/comments`);
  showTakeaway(result);
  showComments(result.comments);
  await Promise.all([session.has_score ? optionalEvidence() : null, listConversations()]);
}

if (await identity(byId("identity"))) showLesson().catch(error => feedback(status, error.message, true));
else feedback(status, "Sign in to open this lesson.");

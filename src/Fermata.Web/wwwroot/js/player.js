import { byId, el, feedback, mountPipelineProgress } from "./common.js";
import { mountPeerComments } from "./peer-comments.js";

function showTakeaway(result) {
  const takeaway = byId("takeaway");
  const { lesson: plan } = result;
  takeaway.replaceChildren(el("p", plan?.artistic_summary ?? result.summary, { class: "prose" }));
  function appendList(parent, title, lines) {
    if (!lines?.length) return;
    const list = el("ul");
    list.append(...lines.map(line => el("li", line)));
    parent.append(el("h3", title), list);
  }

  appendList(takeaway, "What works", plan?.what_works);
  const practice = el("section");
  if (plan?.areas_to_develop?.length) {
    const areas = el("ul", null, { class: "practice-list" });
    for (const { focus, priority, exercise } of plan.areas_to_develop) {
      const item = el("li");
      item.append(el("strong", focus), " ", el("span", priority, { class: "badge" }), el("div", exercise));
      areas.append(item);
    }
    practice.append(areas);
  }
  appendList(practice, "This week", plan?.this_week_practice);
  if (plan?.next_take) practice.append(el("h3", "Next take"), el("p", plan.next_take, { class: "prose" }));
  if (practice.hasChildNodes()) {
    practice.prepend(el("h2", "Take-home practice"));
    takeaway.append(practice);
  }
}

function drillForm(source, comment) {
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
      const drill = await source.uploadDrill(comment.id, new FormData(form));
      location.assign(drill.page_url);
    } catch (error) {
      feedback(output, error.message, true);
      button.disabled = false;
    }
  };
  return form;
}

function showComments(source, video, comments, selectComment, revealPlayback) {
  const target = byId("comments");
  target.replaceChildren();
  for (const [index, comment] of comments.entries()) {
    const card = el("article", null, { class: "record" });
    card.append(el("h3", comment.summary), el("p", comment.text, { class: "prose" }));
    if (Number.isFinite(comment.start)) {
      const seek = el("button", `Play from ${comment.start.toFixed(1)}s`, { class: "secondary", type: "button" });
      seek.onclick = () => {
        selectComment(index);
        revealPlayback();
        video.play().catch(error => feedback(byId("status"), error.message, true));
      };
      card.append(seek);
    }
    if (source.capabilities.canDrill && comment.id) card.append(drillForm(source, comment));
    target.append(card);
  }
  if (!comments.length) target.textContent = "No comments for this take.";
}

function commentTime(seconds) {
  return `${Math.floor(seconds / 60)}:${String(Math.floor(seconds % 60)).padStart(2, "0")}`;
}

function pinTone(comment) {
  if (["positive", "strength"].includes(comment.valence?.toLowerCase())) return "strength";
  if (["high", "critical"].includes(comment.severity?.toLowerCase())) return "priority";
  return "note";
}

function mountCommentPlayback(video, comments) {
  const rail = byId("comment-rail");
  const progress = byId("playback-progress");
  const pins = byId("comment-pins");
  const summary = byId("comment-summary");
  const location = byId("comment-location");
  const text = byId("comment-text");
  const previous = byId("previous-comment");
  const next = byId("next-comment");
  const markers = comments.map((comment, index) => {
    if (!Number.isFinite(comment.start)) return null;
    const tone = pinTone(comment);
    const label = `${tone === "priority" ? "High priority" : tone === "strength" ? "Strength" : "Note"} at ${commentTime(comment.start)}: ${comment.summary}`;
    const pin = el("button", null, {
      class: "comment-pin", type: "button", "data-tone": tone, "aria-label": label, title: label
    });
    pin.onclick = event => {
      if (!event.detail) return select(index);
      const { left, width } = pins.getBoundingClientRect();
      const distance = i => Math.abs(event.clientX - (left + width * (parseFloat(markers[i].style.left) / 100)));
      const closest = markers.reduce((best, marker, i) =>
        marker && distance(i) < distance(best) ? i : best, index);
      select(closest);
    };
    pins.append(pin);
    return pin;
  });
  let selected = -1, displayed;

  const matches = ({ start, end }, time) => Number.isFinite(start) && start <= time && time <= (end ?? start + 6);

  function update() {
    const time = video.currentTime;
    progress.value = time;
    const current = comments[selected];
    if (current && Number.isFinite(current.start) && !matches(current, time)
      && time !== Math.min(current.start, Number.isFinite(video.duration) ? video.duration : Infinity)) selected = -1;
    const active = selected >= 0 ? selected : comments.findLastIndex(comment => matches(comment, time));
    if (active !== displayed) {
      markers[displayed]?.removeAttribute("aria-current");
      markers[active]?.setAttribute("aria-current", "true");
      displayed = active;
      const comment = comments[active];
      summary.hidden = !comment;
      summary.textContent = comment?.summary ?? "";
      const badge = [];
      if (comment?.measure != null) badge.push(`Bar ${comment.measure}`);
      if (Number.isFinite(comment?.start)) badge.push(commentTime(comment.start));
      location.hidden = !badge.length;
      location.textContent = badge.join(" · ");
      text.textContent = comment?.text ?? (comments.length
        ? "Choose a timeline pin or step through the notes." : "No comments for this take.");
    }
    previous.disabled = stepIndex(-1) < 0;
    const upcoming = stepIndex(1);
    next.disabled = upcoming < 0 || upcoming >= comments.length;
  }

  function updateDuration() {
    const duration = video.duration;
    rail.hidden = !Number.isFinite(duration) || duration <= 0;
    if (rail.hidden) return;
    progress.max = duration;
    for (const [index, pin] of markers.entries()) {
      if (!pin) continue;
      pin.style.left = `${Math.max(0, Math.min(1, comments[index].start / duration)) * 100}%`;
    }
    update();
  }

  function select(index) {
    const comment = comments[index];
    if (!comment) return;
    selected = index;
    if (Number.isFinite(comment.start)) video.currentTime = comment.start;
    update();
  }

  function stepIndex(direction) {
    if (displayed >= 0) return displayed + direction;
    if (direction < 0) return comments.findLastIndex(comment => comment.start != null && comment.start < video.currentTime);
    return comments.findIndex(comment => comment.start == null || comment.start >= video.currentTime);
  }

  byId("comment-navigation").hidden = !comments.length;
  previous.onclick = () => select(stepIndex(-1));
  next.onclick = () => select(stepIndex(1));
  let touchStart;
  const strip = byId("active-comment");
  strip.addEventListener("pointerdown", event => {
    if (event.pointerType !== "touch" || !event.isPrimary || event.target.closest("button")) return;
    touchStart = event;
    strip.setPointerCapture(event.pointerId);
  });
  strip.addEventListener("pointerup", event => {
    if (touchStart?.pointerId !== event.pointerId) return;
    const dx = event.clientX - touchStart.clientX;
    const dy = event.clientY - touchStart.clientY;
    touchStart = null;
    if (Math.abs(dx) >= 48 && Math.abs(dx) > Math.abs(dy)) select(stepIndex(dx < 0 ? 1 : -1));
  });
  strip.addEventListener("pointercancel", () => { touchStart = null; });
  for (const event of ["loadedmetadata", "durationchange", "emptied"]) video.addEventListener(event, updateDuration);
  for (const event of ["timeupdate", "seeking"]) video.addEventListener(event, update);
  video.addEventListener("play", () => {
    if (selected >= 0 && !Number.isFinite(comments[selected].start)) selected = -1;
    update();
  });
  update();
  updateDuration();
  return {
    select,
    reveal() {
      strip.scrollIntoView({ block: "nearest" });
      summary.focus({ preventScroll: true });
    }
  };
}

function followScore(video, source, map, prep) {
  const bars = map.bars.filter(bar => Number.isFinite(bar.start_sec)).sort((a, b) => a.start_sec - b.start_sec);
  const image = byId("score-image");
  const highlight = byId("highlight");
  const measure = byId("measure");
  const picker = byId("score-measure");
  const figure = byId("score-page");
  const coords = [["left", "x"], ["top", "y"], ["width", "w"], ["height", "h"]];
  const firstPage = bars[0]?.page ?? prep.first_music_page ?? 1;
  let page, pageBars = [];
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
      image.src = source.scorePageUrl(targetPage);
      image.alt = `Score page ${targetPage}`;
      page = targetPage;
      pageBars = bars.filter(bar => bar.page === page);
      picker.replaceChildren(el("option", "Select a bar", { value: "" }),
        ...pageBars.map((bar, i) => el("option", `Bar ${bar.measure}`, { value: i })));
      byId("measure-picker").hidden = !pageBars.length;
      figure.toggleAttribute("data-seekable", pageBars.some(bar => bar.bbox));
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
  picker.onchange = () => {
    if (picker.value !== "") video.currentTime = pageBars[Number(picker.value)].start_sec;
    picker.value = "";
  };
  image.onclick = event => {
    if (!image.complete || !image.naturalWidth) return;
    const { left, top, width, height } = image.getBoundingClientRect();
    const x = (event.clientX - left) / width;
    const y = (event.clientY - top) / height;
    const hit = pageBars.find(({ bbox }) =>
      bbox && bbox.x <= x && x <= bbox.x + bbox.w && bbox.y <= y && y <= bbox.y + bbox.h);
    if (hit) video.currentTime = hit.start_sec;
  };
  video.addEventListener("seeking", update);
  video.addEventListener("timeupdate", update);
  update();
  return number => bars.find(bar => bar.measure === number)?.start_sec;
}

function showTuning(video, data) {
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

async function optionalEvidence(video, source) {
  const { map, prep, tuning } = await source.loadOptionalEvidence();
  const alignedTime = map && prep ? followScore(video, source, map, prep) : undefined;
  if (tuning) showTuning(video, tuning);
  return alignedTime;
}

async function mountChat(chat) {
  const chats = byId("conversations");
  const messages = byId("messages");
  const chatForm = byId("chat");
  const chatStatus = byId("chat-status");
  const deleteChat = byId("delete-chat");

  function addMessage(role, text) {
    const message = el("p", text, { class: "record" });
    message.prepend(el("strong", `${role === "user" ? "You" : "Teacher"}: `));
    messages.append(message);
    messages.scrollTop = messages.scrollHeight;
    return message;
  }

  async function listConversations(active = "") {
    const items = await chat.list();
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
    const selected = chats.value;
    const items = selected ? (await chat.load(selected)).messages : [];
    if (chats.value !== selected) return;
    messages.replaceChildren();
    for (const item of items) addMessage(item.role, item.content);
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
      let active = "";
      await chat.sendStream(message, chats.value || null, item => {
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
      await chat.delete(chats.value);
      await listConversations();
      await loadConversation();
    } catch (error) { feedback(chatStatus, error.message, true); }
  };
  await listConversations().catch(error => feedback(chatStatus, error.message, true));
}

function mountDrawer(capabilities, refreshPeers, desktopDrawer) {
  const drawer = byId("lesson-drawer");
  const toggle = byId("drawer-toggle");
  const peerToggle = byId("peer-comments-toggle");
  const peerPanel = byId("peer-comments");
  const peerTab = byId("peer-comments-tab");
  byId("chat-tab").hidden = !capabilities.canChat;
  const tabs = [...drawer.querySelectorAll('[role="tab"]')];
  let active = tabs[0];
  let opener = toggle;

  function syncPeerExpanded() {
    peerToggle.setAttribute("aria-expanded", !drawer.hidden && active === peerTab);
  }

  function activate(tab, refresh = true) {
    active = tab;
    for (const button of tabs) {
      const selected = button === tab;
      button.setAttribute("aria-selected", selected);
      button.tabIndex = selected ? 0 : -1;
      byId(button.getAttribute("aria-controls")).hidden = !selected;
    }
    syncPeerExpanded();
    if (refresh && tab === peerTab) refreshPeers();
  }

  function setOpen(open, moveFocus = true) {
    drawer.hidden = !open;
    byId("lesson-layout").classList.toggle("drawer-open", open);
    toggle.setAttribute("aria-expanded", open);
    toggle.textContent = open ? "Close lesson drawer" : "Open lesson drawer";
    syncPeerExpanded();
    if (moveFocus) (open ? active : opener.hidden ? toggle : opener).focus();
  }

  toggle.onclick = () => {
    const open = drawer.hidden;
    opener = toggle;
    setOpen(open);
    if (open && active === peerTab) refreshPeers();
  };
  peerToggle.onclick = () => {
    opener = peerToggle;
    activate(peerTab);
    setOpen(true, false);
    const textarea = peerPanel.querySelector("form:not([hidden]) textarea");
    (desktopDrawer.matches && textarea ? textarea : peerPanel).focus();
  };
  byId("drawer-close").onclick = () => setOpen(false);
  drawer.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.preventDefault();
      setOpen(false);
    }
  });
  for (const tab of tabs) {
    tab.onclick = () => activate(tab);
    tab.onkeydown = event => {
      const visible = tabs.filter(button => !button.hidden);
      const index = visible.indexOf(tab);
      const target = { ArrowLeft: (index + visible.length - 1) % visible.length,
        ArrowRight: (index + 1) % visible.length, Home: 0, End: visible.length - 1 }[event.key];
      if (!Number.isInteger(target)) return;
      event.preventDefault();
      activate(visible[target]);
      visible[target].focus();
    };
  }
  return {
    syncPeerTab() {
      peerToggle.hidden = peerTab.hidden = !capabilities.peerComments;
      if (peerTab.hidden && active === peerTab) {
        activate(tabs[0]);
        if (drawer.contains(document.activeElement)) active.focus();
      }
    },
    defaultToPeers() {
      activate(peerTab, false);
      if (desktopDrawer.matches) setOpen(true, false);
    },
    closeMobile() {
      if (!desktopDrawer.matches) setOpen(false, false);
    }
  };
}

export function mountLessonPlayer(source, { signedIn, onOwnerReady }) {
  const video = byId("video");
  const status = byId("status");
  const reportError = error => feedback(status, error.message, true);
  const brief = byId("takeaway-brief");
  brief.ontoggle = () => byId("takeaway-toggle").setAttribute("aria-expanded", brief.open);

  function watchSession(session) {
    mountPipelineProgress(byId("progress"), {
      sessionId: source.sessionId, eventsUrl: source.eventsUrl(), session,
      onReady: () => showLesson().catch(reportError),
      onFailed: showRetry
    });
  }

  function showRetry(message) {
    feedback(status, message, true);
    if (!source.capabilities.canRerun) return;
    const retry = el("button", "Rerun lesson", { type: "button" });
    retry.onclick = async () => {
      retry.disabled = true;
      try {
        await source.rerun();
        feedback(status, "");
        watchSession();
      } catch (error) {
        reportError(error);
        status.append(" ", retry);
        retry.disabled = false;
      }
    };
    status.append(" ", retry);
  }

  async function showLesson() {
    const { session } = await source.loadManifest();
    byId("piece").textContent = [session.repertoire, session.movement].filter(Boolean).join(" · ") || "Lesson player";
    const mode = byId("mode");
    mode.hidden = false;
    mode.textContent = session.has_score ? "Score-grounded take" : "Quick Take · no score or measured intonation";
    if (!source.capabilities.isOwner) {
      byId("shared-badge").hidden = false;
      const owner = byId("shared-owner");
      owner.textContent = `Shared by ${session.owner_display_name}`;
      owner.hidden = false;
    }
    if (session.state !== "ready") {
      if (source.capabilities.isOwner) watchSession(session);
      else feedback(status, "This lesson is not ready to play.");
      return;
    }
    const result = await source.loadComments();
    const comments = result.comments.slice().sort((a, b) => (a.start ?? Infinity) - (b.start ?? Infinity));
    showTakeaway(result);
    const playback = mountCommentPlayback(video, comments);
    const desktopDrawer = matchMedia("(min-width: 64rem)");
    const peerToggle = byId("peer-comments-toggle");
    let alignedTime;
    const peers = mountPeerComments(video, signedIn, (timestamp, measure) => {
      const time = timestamp ?? alignedTime?.(measure)
        ?? result.measure_timestamps?.find(bar => bar.measure === measure)?.start;
      if (!Number.isFinite(time)) return false;
      video.currentTime = time;
      drawer.closeMobile();
      const target = timestamp == null && !byId("score").hidden ? byId("score") : video;
      target.scrollIntoView({ block: "nearest" });
      if (!desktopDrawer.matches) video.focus({ preventScroll: true });
      return true;
    }, count => {
      peerToggle.textContent = count ? `Peer critiques (${count})` : "Peer critiques";
    });
    const drawer = mountDrawer(source.capabilities, peers.refresh, desktopDrawer);
    function syncPeerTab() {
      peers.setSource(source.capabilities.peerComments
        ? source.capabilities.isOwner ? source.peerSource : source
        : null);
      drawer.syncPeerTab();
    }
    showComments(source, video, comments, playback.select, () => {
      drawer.closeMobile();
      playback.reveal();
    });
    feedback(status, "");
    byId("progress").hidden = true;
    byId("lesson").hidden = false;
    video.src = source.videoUrl();
    if (onOwnerReady) onOwnerReady(session.sharing, syncPeerTab);
    else syncPeerTab();
    if (source.capabilities.peerComments && !source.capabilities.isOwner) drawer.defaultToPeers();
    await Promise.all([
      session.has_score ? optionalEvidence(video, source).then(lookup => { alignedTime = lookup; }) : null,
      source.capabilities.canChat ? mountChat(source.chat) : null
    ]);
  }

  return showLesson().catch(reportError);
}

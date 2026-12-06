import { byId, el, feedback } from "./ui.js";

export function mountPeerComments(video, signedIn, seek, updateCount) {
  const list = byId("peer-comment-list");
  const form = byId("peer-comment-form");
  const status = byId("peer-status");
  const capture = byId("peer-use-time");
  const clear = byId("peer-clear-time");
  const submit = form.querySelector("button[type=submit]");
  const signIn = byId("peer-sign-in");
  let source, timestamp, latestLoad = 0;
  let comments = [];

  function showSignIn() {
    signIn.hidden = signedIn;
    form.hidden = !signedIn;
    if (!signedIn) {
      const links = [...byId("identity").querySelectorAll("a")].map(link => link.cloneNode(true));
      if (!links.length) links.push(el("a", "Reload to sign in", { href: location.pathname + location.search }));
      signIn.replaceChildren(el("span", "Sign in to post a critique."), ...links);
    }
  }

  function report(error) {
    if (error.status === 401) {
      signedIn = false;
      showSignIn();
    }
    feedback(status, error.message, true);
  }

  function setTimestamp(value) {
    timestamp = value;
    byId("peer-time").textContent = value == null ? "" : `${value.toFixed(1)}s attached`;
    clear.hidden = value == null;
  }

  function render(next) {
    comments = next;
    updateCount(comments.length);
    list.replaceChildren();
    if (!comments.length) list.textContent = "No peer critiques yet.";
    for (const comment of comments) {
      const { comment_id: id, author_display_name: author, timestamp_sec: time, measure } = comment;
      const item = el("article", null, { class: "record peer-comment" });
      item.append(el("strong", author), el("p", comment.body, { class: "prose" }));
      const actions = el("div", null, { class: "row" });
      if (time != null || measure != null) {
        const label = [time != null ? `${time.toFixed(1)}s` : null, measure != null ? `Measure ${measure}` : null].filter(Boolean);
        const jump = el("button", label.join(" · "), { class: "secondary", type: "button" });
        jump.onclick = () => {
          if (seek(time, measure)) feedback(status, "");
          else feedback(status, "No playback time is available for this measure.");
        };
        actions.append(jump);
      }
      if (signedIn && comment.can_delete) {
        const remove = el("button", "Delete", { class: "secondary", type: "button", "aria-label": `Delete critique by ${author}` });
        remove.onclick = async () => {
          if (!confirm("Delete this critique?")) return;
          const active = source;
          remove.disabled = true;
          try {
            await active.deletePeerComment(id);
            if (source === active) {
              render(comments.filter(comment => comment.comment_id !== id));
              await refresh();
            }
          } catch (error) {
            if (source === active) report(error);
            remove.disabled = false;
          }
        };
        actions.append(remove);
      }
      if (actions.hasChildNodes()) item.append(actions);
      list.append(item);
    }
  }

  async function refresh() {
    if (!source) return;
    const load = ++latestLoad;
    feedback(status, list.hasChildNodes() ? "" : "Loading critiques…");
    try {
      const comments = await source.loadPeerComments();
      if (load !== latestLoad) return;
      render(comments);
      feedback(status, "");
    } catch (error) {
      if (load === latestLoad) report(error);
    }
  }

  capture.disabled = video.readyState === 0;
  video.addEventListener("loadedmetadata", () => { capture.disabled = false; });
  capture.onclick = () => setTimestamp(video.currentTime);
  clear.onclick = () => setTimestamp(null);
  form.onsubmit = async event => {
    event.preventDefault();
    const active = source;
    const body = form.elements.body.value.trim();
    if (!active || !signedIn) return;
    if (!body) {
      feedback(status, "Enter a critique before posting.", true);
      return;
    }
    const measure = form.elements.measure.valueAsNumber;
    submit.disabled = true;
    feedback(status, "Posting critique…");
    try {
      const posted = await active.addPeerComment({ body, timestamp_sec: timestamp, measure: Number.isNaN(measure) ? null : measure });
      if (source === active) {
        if (!comments.some(comment => comment.comment_id === posted.comment_id)) render([...comments, posted]);
        form.reset();
        setTimestamp(null);
        await refresh();
      }
    } catch (error) {
      if (source === active) report(error);
    } finally {
      if (source === active) submit.disabled = false;
    }
  };

  showSignIn();
  return {
    refresh,
    setSource(next) {
      if (source === next) return;
      source = next;
      latestLoad++;
      comments = [];
      updateCount(0);
      list.replaceChildren();
      feedback(status, "");
      form.reset();
      setTimestamp(null);
      submit.disabled = false;
      if (source) refresh();
    }
  };
}

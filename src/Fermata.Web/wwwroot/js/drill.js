import { byId, feedback, identity, json } from "./common.js";

const id = encodeURIComponent(location.pathname.split("/")[2] ?? "");
const status = byId("status");

async function showDrill() {
  const data = await json(`/drills/${id}`);
  const parent = data.session.metadata.parent_session_id;
  if (parent) byId("lesson").href = `/lessons/${encodeURIComponent(parent)}/player`;
  if (data.session.state !== "ready") {
    feedback(status, "Listening to your clip…");
    const stream = new EventSource(`/api/sessions/${id}/events`);
    stream.addEventListener("pipeline", event => {
      const item = JSON.parse(event.data);
      if (item.stage !== "ready") return;
      stream.close();
      if (item.status === "completed") showDrill().catch(error => feedback(status, error.message, true));
      else feedback(status, item.error?.error ?? item.message ?? "Listening was interrupted.", true);
    });
    stream.onerror = () => feedback(status, "Connection interrupted. Reconnecting…");
    return;
  }
  feedback(status, "");
  byId("result").hidden = false;
  byId("clip").src = `/drills/${id}/audio`;
  byId("exercise").textContent = data.session.metadata.drill_instruction ?? "";
  byId("feedback").textContent = data.feedback ?? "No feedback was returned.";
}

if (await identity(byId("identity"))) showDrill().catch(error => feedback(status, error.message, true));
else feedback(status, "Sign in to open this drill.");

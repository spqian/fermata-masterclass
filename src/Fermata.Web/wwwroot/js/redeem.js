import { body, byId, feedback, identity, json } from "./common.js";

const invite = new URLSearchParams(location.search).get("invite");
const status = byId("status");
const button = byId("redeem");
const session = identity(byId("identity"));

async function preview() {
  if (!invite) throw new Error("Open the full invitation link from your teacher.");
  const data = await json(`/api/sponsorships/redeem/preview?${new URLSearchParams({ invite })}`);
  byId("teacher").textContent = `Invited by ${data.teacher_name}`;
  byId("terms").textContent = `${data.label ? `${data.label} · ` : ""}${data.daily_lesson_cap} lessons per day · ${data.seats_remaining} seats remaining`;
  button.hidden = !(await session);
  feedback(status, button.hidden ? "Sign in to accept this invitation." : "Your performances and lessons remain private.");
}

button.onclick = async () => {
  button.disabled = true;
  try {
    const data = await json("/api/sponsorships/redeem", body("POST", { invite }));
    feedback(status, `Sponsorship active · ${data.lessons_remaining_today} lessons available today.`);
    button.hidden = true;
    byId("upload").hidden = false;
    history.replaceState(null, "", "/redeem");
  } catch (error) {
    feedback(status, error.message, true);
    button.disabled = false;
  }
};

preview().catch(error => feedback(status, error.message, true));

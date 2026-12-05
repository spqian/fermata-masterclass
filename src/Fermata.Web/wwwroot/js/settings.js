import { byId, body, el, feedback, identity, json, request } from "./common.js";

const profileUrl = "/api/me/profile";
const root = "/api/sponsorships";
const status = byId("status");

function showProfile(profile) {
  byId("key").value = "";
  byId("key-state").textContent = profile.has_gemini_key ? `Key saved ${profile.gemini_key_masked}` : "No key saved";
  const select = byId("model");
  const model = profile.preferred_model || "gemini-4-carbon";
  if (![...select.options].some(o => o.value === model)) {
    select.append(el("option", `${model} (legacy)`, { value: model }));
  }
  select.value = model;
  byId("clear").disabled = !profile.has_gemini_key;
}

function action(label, run) {
  const button = el("button", label, { type: "button", class: "secondary" });
  button.onclick = () => safely(run);
  return button;
}

async function showInvites() {
  const { invites } = await json(`${root}/invites`);
  const list = byId("invites");
  list.replaceChildren();
  for (const invite of invites) {
    const row = el("div", null, { class: "record" });
    const available = !invite.revoked_at && (!invite.expires_at || new Date(invite.expires_at) > new Date());
    row.append(el("p", `${invite.label || "Invite"} · ${invite.redemptions}/${invite.max_redemptions} redeemed${invite.revoked_at ? " · revoked" : ""}`));
    if (available) {
      const link = new URL(invite.url, location.origin).href;
      row.append(el("input", null, { value: link, readonly: "", "aria-label": "Invite URL" }),
        action("Copy link", async () => { await navigator.clipboard.writeText(link); feedback(status, "Invite link copied."); }),
        action("Revoke invite", async () => {
          if (!confirm("Revoke this invite and end its student access?")) return;
          await request(`${root}/invites/${encodeURIComponent(invite.invite_id)}/revoke`, { method: "POST" });
          await Promise.all([showInvites(), showStudents()]);
        }));
    }
    list.append(row);
  }
  if (!invites.length) list.textContent = "No invitations yet.";
}

async function showStudents() {
  const { students } = await json(`${root}/students`);
  const list = byId("students");
  list.replaceChildren();
  for (const student of students) {
    const row = el("div", `${student.student_id} · ${student.status} `, { class: "record" });
    if (student.status === "active") row.append(action("Revoke access", async () => {
      await request(`${root}/students/${encodeURIComponent(student.student_id)}`, { method: "DELETE" });
      await showStudents();
    }));
    list.append(row);
  }
  if (!students.length) list.textContent = "No students yet.";
}

async function showSponsorship() {
  const mine = await json(`${root}/me`);
  byId("sponsorship").textContent = mine.sponsored
    ? `Sponsored by ${mine.teacher_name} · ${mine.lessons_remaining_today} lessons remaining today`
    : "You are not using a sponsorship. A teacher can send you an invite link.";
  byId("leave").hidden = !mine.sponsored;
}

async function safely(run) {
  try { await run(); } catch (error) { feedback(status, error.message, true); }
}

byId("profile").onsubmit = event => {
  event.preventDefault();
  safely(async () => {
    const input = { preferred_model: byId("model").value };
    if (byId("key").value) input.gemini_api_key = byId("key").value;
    showProfile(await json(profileUrl, body("PATCH", input)));
    feedback(status, "Settings saved.");
  });
};
byId("clear").onclick = () => safely(async () => {
  showProfile(await json(profileUrl, body("PATCH", { gemini_api_key: null })));
  feedback(status, "Key cleared.");
});
byId("leave").onclick = () => safely(async () => {
  await request(`${root}/me/leave`, { method: "POST" });
  await showSponsorship();
});
byId("invite").onsubmit = event => {
  event.preventDefault();
  safely(async () => {
    const data = Object.fromEntries(new FormData(event.target));
    for (const field of ["max_redemptions", "daily_lesson_cap", "expires_in_days"]) data[field] = Number(data[field]);
    await json(`${root}/invites`, body("POST", data));
    await showInvites();
    feedback(status, "Invite created. Copy its link to share it.");
  });
};

if (await identity(byId("identity"))) {
  byId("settings").hidden = false;
  await safely(() => Promise.all([json(profileUrl).then(showProfile), showInvites(), showStudents(), showSponsorship()]));
} else feedback(status, "Sign in to manage your settings.");

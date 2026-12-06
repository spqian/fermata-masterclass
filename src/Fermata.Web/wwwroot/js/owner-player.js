import { byId, feedback, identity } from "./common.js";
import { OwnerLessonSource, PublicLessonSource, sharePath } from "./lesson-source.js";
import { mountLessonPlayer } from "./player.js";

function mountShareControls(source, initialSharing, syncPeerTab) {
  const visibility = byId("visibility");
  const link = byId("share-link");
  const status = byId("share-status");
  const descriptions = {
    private: "Only you can view this lesson.",
    unlisted: "Anyone with the link can view this lesson. It won't appear in Community.",
    community: "Anyone with the link can view this lesson. It also appears in the Community feed."
  };
  let saved;

  function render(sharing) {
    saved = sharing?.visibility ?? "private";
    visibility.value = saved;
    byId("visibility-badge").textContent = visibility.selectedOptions[0].textContent;
    byId("visibility-description").textContent = descriptions[saved];
    const token = saved === "private" ? null : sharing?.share_token;
    link.value = token ? `${location.origin}${sharePath(token)}` : "";
    byId("share-link-controls").hidden = !token;
    source.setSharing(sharing);
    syncPeerTab();
  }

  visibility.onchange = async () => {
    visibility.disabled = true;
    feedback(status, "Saving visibility…");
    try {
      render(await source.setVisibility(visibility.value));
      feedback(status, "Visibility updated.");
    } catch (error) {
      visibility.value = saved;
      feedback(status, error.message, true);
    } finally {
      visibility.disabled = false;
    }
  };
  byId("copy-share-link").onclick = async () => {
    try {
      await navigator.clipboard.writeText(link.value);
      feedback(status, "Share link copied.");
    } catch {
      link.select();
      feedback(status, "Could not copy automatically. Copy the selected link.", true);
    }
  };
  render(initialSharing);
  byId("lesson-share").hidden = false;
}

const [ , route, id = "" ] = location.pathname.split("/");
const user = await identity(byId("identity"));
if (route === "share") {
  await mountLessonPlayer(new PublicLessonSource(id), { signedIn: !!user });
} else if (user) {
  const source = new OwnerLessonSource(id);
  await mountLessonPlayer(source, {
    signedIn: true,
    onOwnerReady: (sharing, syncPeerTab) => mountShareControls(source, sharing, syncPeerTab)
  });
} else {
  feedback(byId("status"), "Sign in to open this lesson.");
}

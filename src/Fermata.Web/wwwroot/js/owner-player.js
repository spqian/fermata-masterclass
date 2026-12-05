import { byId, feedback, identity } from "./common.js";
import { OwnerLessonSource } from "./lesson-source.js";
import { mountLessonPlayer } from "./player.js";

if (await identity(byId("identity"))) {
  const sessionId = location.pathname.split("/")[2] ?? "";
  mountLessonPlayer(new OwnerLessonSource(sessionId));
} else {
  feedback(byId("status"), "Sign in to open this lesson.");
}

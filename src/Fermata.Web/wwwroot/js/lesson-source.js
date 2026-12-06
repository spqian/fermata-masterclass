import { body, json, request } from "./common.js";

export const sharePath = token => `/share/${encodeURIComponent(token)}`;

/**
 * Playback sources provide capabilities, a manifest and comments, optional
 * { map, prep, tuning } evidence, and media URLs. Sources that enable owner
 * tools also provide the corresponding progress, rerun, chat or drill methods.
 */
class LessonDataSource {
  constructor(url) { this.url = url; }
  loadComments() { return json(`${this.url}/comments`); }
  videoUrl() { return `${this.url}/video`; }
  scorePageUrl(page) { return `${this.url}/score-page/${page}`; }

  async loadOptionalEvidence() {
    const optional = async route => {
      try { return await json(`${this.url}/${route}`); }
      catch (error) { if (error.status !== 404) throw error; return null; }
    };
    const [map, prep, tuning] = await Promise.all(["score-map", "score-prep", "intonation"].map(optional));
    return { map, prep, tuning };
  }
}

export class PublicLessonSource extends LessonDataSource {
  capabilities = { isOwner: false, canChat: false, canDrill: false, canRerun: false, peerComments: true };

  constructor(token) { super(`/api${sharePath(token)}`); }

  async loadManifest() {
    const lesson = await json(this.url);
    return { session: { ...lesson, repertoire: lesson.piece_name, state: "ready" } };
  }

  loadPeerComments() { return json(`${this.url}/peer-comments`); }
  addPeerComment(payload) { return json(`${this.url}/peer-comments`, body("POST", payload)); }
  deletePeerComment(commentId) {
    return request(`${this.url}/peer-comments/${encodeURIComponent(commentId)}`, { method: "DELETE" });
  }
}

export class OwnerLessonSource extends LessonDataSource {
  capabilities = { isOwner: true, canChat: true, canDrill: true, canRerun: true, peerComments: false };
  peerSource = null;

  constructor(sessionId) {
    super(`/lessons/${encodeURIComponent(sessionId)}`);
    this.sessionId = sessionId;
  }

  loadManifest() { return json(`${this.url}/manifest`); }
  eventsUrl() { return `${this.url}/events`; }
  rerun() { return request(`${this.url}/rerun`, { method: "POST" }); }
  setVisibility(visibility) {
    return json(`/api${this.url}/visibility`, body("PUT", { visibility }));
  }

  setSharing(sharing) {
    const token = sharing?.visibility !== "private" ? sharing?.share_token : null;
    const enabled = !!token;
    if (enabled !== this.capabilities.peerComments)
      this.peerSource = enabled ? new PublicLessonSource(token) : null;
    this.capabilities.peerComments = enabled;
  }

  uploadDrill(commentId, data) {
    return json(`${this.url}/comments/${encodeURIComponent(commentId)}/practice-clip`,
      { method: "POST", body: data });
  }

  #chatUrl = id => `${this.url}/chat/${encodeURIComponent(id)}`;
  chat = {
    list: () => json(`${this.url}/chat`),
    load: id => json(this.#chatUrl(id)),
    delete: id => request(this.#chatUrl(id), { method: "DELETE" }),
    sendStream: async (message, conversationId, onEvent) => {
      const options = body("POST", { message, conversation_id: conversationId });
      options.headers.Accept = "text/event-stream";
      const response = await request(`${this.url}/chat`, options);
      const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
      let buffer = "";
      try {
        for (let part = await reader.read(); !part.done; part = await reader.read()) {
          buffer += part.value;
          for (let split = buffer.match(/\r?\n\r?\n/); split; split = buffer.match(/\r?\n\r?\n/)) {
            const data = buffer.slice(0, split.index).split(/\r?\n/).find(line => line.startsWith("data:"));
            buffer = buffer.slice(split.index + split[0].length);
            if (data) onEvent(JSON.parse(data.slice(5)));
          }
        }
      } finally { await reader.cancel(); }
    }
  };
}

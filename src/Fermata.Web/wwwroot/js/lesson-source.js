import { body, json, request } from "./common.js";

/**
 * Playback sources provide capabilities, a manifest and comments, optional
 * { map, prep, tuning } evidence, and media URLs. Sources that enable owner
 * tools also provide the corresponding progress, rerun, chat or drill methods.
 */
export class OwnerLessonSource {
  capabilities = { isOwner: true, canChat: true, canDrill: true, canRerun: true, peerComments: false };
  #url;

  constructor(sessionId) {
    this.sessionId = sessionId;
    this.#url = `/lessons/${encodeURIComponent(sessionId)}`;
  }

  loadManifest() { return json(`${this.#url}/manifest`); }
  loadComments() { return json(`${this.#url}/comments`); }
  videoUrl() { return `${this.#url}/video`; }
  scorePageUrl(page) { return `${this.#url}/score-page/${page}`; }
  eventsUrl() { return `${this.#url}/events`; }
  rerun() { return request(`${this.#url}/rerun`, { method: "POST" }); }

  async loadOptionalEvidence() {
    const optional = async route => {
      try { return await json(`${this.#url}/${route}`); }
      catch (error) { if (error.status !== 404) throw error; return null; }
    };
    const [map, prep, tuning] = await Promise.all(["score-map", "score-prep", "intonation"].map(optional));
    return { map, prep, tuning };
  }

  uploadDrill(commentId, data) {
    return json(`${this.#url}/comments/${encodeURIComponent(commentId)}/practice-clip`,
      { method: "POST", body: data });
  }

  #chatUrl = id => `${this.#url}/chat/${encodeURIComponent(id)}`;
  chat = {
    list: () => json(`${this.#url}/chat`),
    load: id => json(this.#chatUrl(id)),
    delete: id => request(this.#chatUrl(id), { method: "DELETE" }),
    sendStream: async (message, conversationId, onEvent) => {
      const options = body("POST", { message, conversation_id: conversationId });
      options.headers.Accept = "text/event-stream";
      const response = await request(`${this.#url}/chat`, options);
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

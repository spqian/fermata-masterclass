export const byId = id => document.getElementById(id);

export async function request(url, options) {
  const response = await fetch(url, options);
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    throw Object.assign(new Error(body.detail ?? `Request failed (${response.status}).`), { status: response.status });
  }
  return response;
}

export async function json(url, options) {
  return (await request(url, options)).json();
}

export function body(method, value) {
  return { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(value) };
}

export function el(tag, text, attrs = {}) {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  for (const [name, value] of Object.entries(attrs)) node.setAttribute(name, value);
  return node;
}

export function feedback(node, message, error = false) {
  node.textContent = message;
  node.classList.toggle("error", error);
}

export async function identity(status) {
  try {
    const user = await json("/auth/me");
    const logout = el("button", "Sign out", { type: "button", class: "secondary" });
    logout.onclick = async () => {
      try { await request("/auth/logout", { method: "POST" }); location.reload(); }
      catch (error) { feedback(status, error.message, true); }
    };
    status.replaceChildren(el("span", user.display_name), logout);
    return user;
  } catch (error) {
    const back = encodeURIComponent(location.pathname + location.search);
    const config = await json("/auth/config").catch(() => ({ google_enabled: true, dev_login_enabled: false }));
    const links = [];
    if (config.dev_login_enabled)
      links.push(el("a", "Dev sign in", { href: `/auth/dev-login?return_to=${back}` }));
    if (config.google_enabled || !config.dev_login_enabled)
      links.push(el("a", "Sign in with Google", { href: `/auth/login?return_to=${back}` }));
    status.replaceChildren(...links);
    return null;
  }
}

// The practice shop's sign-in (see src/shop/pages.ts and PRACTICE_ACCOUNT in src/shop/catalog.ts): account pages send you
// to the sign-in page until you've signed in, and the sign-in page asks for the email, then the password, then a
// one-time code, the way many real ones do. Signing in sets a cookie for /try/shop/. Nothing here is secret: the details
// are on the sign-in page. Plain script, served as is; it runs in the page's head, so gated pages go before they show.
(() => {
  const SHOP = "/try/shop/";
  const ACCOUNT = `${SHOP}account/`;
  const SIGN_IN = `${ACCOUNT}sign-in/`;
  const COOKIE = "trailhead-session";
  const EMAIL = "practice@pinmeld.online";
  const PASSWORD = "trailhead-practice";
  const TOTP_SECRET = "TRAILHEAD234PRAC";

  const signedIn = () => document.cookie.split(";").some((c) => c.trim().startsWith(`${COOKIE}=`));
  const setCookie = (value, maxAge) => {
    const secure = location.protocol === "https:" ? "; Secure" : "";
    document.cookie = `${COOKIE}=${value}; Path=${SHOP}; SameSite=Lax${maxAge === undefined ? "" : `; Max-Age=${maxAge}`}${secure}`;
  };
  const mode = document.documentElement.dataset.account;

  if (mode === "gated") {
    if (!signedIn()) location.replace(`${SIGN_IN}?next=${encodeURIComponent(location.pathname)}`);
    return;
  }
  if (location.pathname.startsWith(`${ACCOUNT}sign-out/`)) {
    setCookie("", 0);
    return;
  }

  /** The 6-digit code for a base32 secret at a 30-second step (RFC 6238, SHA-1). */
  const totp = async (secret, step) => {
    const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    let bits = 0;
    let value = 0;
    const bytes = [];
    for (const char of secret) {
      value = (value << 5) | alphabet.indexOf(char);
      bits += 5;
      if (bits >= 8) {
        bytes.push((value >>> (bits - 8)) & 0xff);
        bits -= 8;
      }
    }
    const key = await crypto.subtle.importKey("raw", new Uint8Array(bytes), { name: "HMAC", hash: "SHA-1" }, false, ["sign"]);
    const counter = new DataView(new ArrayBuffer(8));
    counter.setUint32(0, Math.floor(step / 2 ** 32));
    counter.setUint32(4, step >>> 0);
    const hash = new Uint8Array(await crypto.subtle.sign("HMAC", key, counter.buffer));
    const offset = hash[hash.length - 1] & 0x0f;
    const code = (new DataView(hash.buffer).getUint32(offset) & 0x7fffffff) % 1_000_000;
    return String(code).padStart(6, "0");
  };
  /** Codes from the step before and after count too, for clocks a little out. */
  const codeIsRight = async (code) => {
    const now = Math.floor(Date.now() / 1000 / 30);
    for (const step of [now - 1, now, now + 1]) if ((await totp(TOTP_SECRET, step)) === code) return true;
    return false;
  };

  const start = () => {
    const form = document.querySelector("[data-sign-in]");
    if (!form) return;
    const step = (name) => form.querySelector(`[data-step="${name}"]`);
    const error = form.querySelector("[data-error]");
    const fail = (text) => {
      error.textContent = text;
      error.hidden = false;
    };
    const show = (name) => {
      for (const s of form.querySelectorAll("[data-step]")) s.hidden = s.dataset.step !== name;
      error.hidden = true;
      step(name).querySelector("input")?.focus();
    };
    const next = () => {
      const wanted = new URLSearchParams(location.search).get("next") || "";
      return wanted.startsWith(ACCOUNT) && !wanted.startsWith(SIGN_IN) ? wanted : ACCOUNT;
    };

    form.addEventListener("submit", async (event) => {
      event.preventDefault();
      if (!step("email").hidden) {
        const email = form.email.value.trim().toLowerCase();
        if (email !== EMAIL) return fail(`There's no account for ${email || "that"}. The practice account is ${EMAIL}.`);
        form.querySelector("[data-email]").textContent = email;
        return show("password");
      }
      if (!step("password").hidden) {
        if (form.password.value !== PASSWORD) return fail("That password isn't right.");
        return show("code");
      }
      if (!crypto.subtle) return fail("This browser can't check one-time codes here (it needs https or localhost).");
      if (!(await codeIsRight(form.code.value.trim()))) return fail("That code isn't right, or it's run out. Try the latest one.");
      setCookie("form");
      location.assign(next());
    });
  };

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start);
  else start();
})();

//! Signing in to a server: OAuth authorization code with PKCE in the person's own browser, back to a loopback address
//! (RFC 8252), as the server's `pinmeld-desktop` client. The refresh token is kept in the OS keychain; access tokens only
//! in memory, and never in the webview: the protocol handler adds them to the requests it proxies.

use anyhow::{Context, Result, anyhow, bail};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use rand::RngCore;
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;
use tokio::sync::Mutex;

pub const CLIENT_ID: &str = "pinmeld-desktop";
/// The server only accepts these redirect addresses for the desktop client (FirstPartyClientSeeder.DesktopRedirectUris).
pub const PORTS: [u16; 3] = [47831, 47832, 47833];
const SCOPE: &str = "openid email profile offline_access";
const KEYRING_SERVICE: &str = "pinmeld-desktop";
/// Refresh this long before the access token runs out.
const MARGIN: Duration = Duration::from_secs(60);
const SIGN_IN_TIMEOUT: Duration = Duration::from_secs(10 * 60);

pub struct Pkce {
    pub verifier: String,
    pub challenge: String,
}

impl Pkce {
    pub fn new() -> Self {
        let verifier = random_token();
        Self {
            challenge: challenge_for(&verifier),
            verifier,
        }
    }
}

pub fn challenge_for(verifier: &str) -> String {
    URL_SAFE_NO_PAD.encode(Sha256::digest(verifier.as_bytes()))
}

fn random_token() -> String {
    let mut bytes = [0u8; 32];
    rand::rng().fill_bytes(&mut bytes);
    URL_SAFE_NO_PAD.encode(bytes)
}

pub fn authorize_url(origin: &str, redirect_uri: &str, pkce: &Pkce, state: &str) -> String {
    let mut url = url::Url::parse(origin)
        .and_then(|u| u.join("/connect/authorize"))
        .expect("an origin");
    url.query_pairs_mut()
        .append_pair("client_id", CLIENT_ID)
        .append_pair("redirect_uri", redirect_uri)
        .append_pair("response_type", "code")
        .append_pair("scope", SCOPE)
        .append_pair("code_challenge", &pkce.challenge)
        .append_pair("code_challenge_method", "S256")
        .append_pair("state", state);
    url.into()
}

#[derive(Deserialize)]
struct TokenResponse {
    access_token: String,
    expires_in: Option<u64>,
    refresh_token: Option<String>,
}

/// Why a token request failed: the server said no (sign in again), or it couldn't be asked (try later).
enum TokenError {
    Rejected(String),
    Unreachable(anyhow::Error),
}

#[derive(Default)]
struct Session {
    access: Option<(String, Instant)>,
    /// None until read from the keychain; Some(None) once known to be absent.
    refresh: Option<Option<String>>,
}

pub struct Auth {
    http: reqwest::Client,
    sessions: Mutex<HashMap<String, Arc<Mutex<Session>>>>,
    sign_ins: Mutex<HashMap<String, tokio::task::AbortHandle>>,
}

impl Auth {
    pub fn new(http: reqwest::Client) -> Self {
        Self {
            http,
            sessions: Mutex::default(),
            sign_ins: Mutex::default(),
        }
    }

    async fn session(&self, origin: &str) -> Arc<Mutex<Session>> {
        self.sessions
            .lock()
            .await
            .entry(origin.to_owned())
            .or_default()
            .clone()
    }

    /// A current access token for the server, refreshing it if need be; None when not signed in (or offline).
    /// One refresh at a time per server: the server rotates refresh tokens, and using an old one again would end the
    /// session.
    pub async fn access_token(&self, origin: &str) -> Option<String> {
        let session = self.session(origin).await;
        let mut session = session.lock().await;
        if let Some((token, expires)) = &session.access
            && *expires > Instant::now() + MARGIN
        {
            return Some(token.clone());
        }
        if session.refresh.is_none() {
            session.refresh = Some(keychain_get(origin).await);
        }
        let refresh = session.refresh.clone().flatten()?;
        let form = [
            ("grant_type", "refresh_token"),
            ("refresh_token", refresh.as_str()),
            ("client_id", CLIENT_ID),
        ];
        match self.redeem(origin, &form).await {
            Ok(tokens) => Some(store(origin, &mut session, tokens).await),
            Err(TokenError::Rejected(reason)) => {
                log::info!("{origin}: refresh refused ({reason}); signed out");
                session.access = None;
                session.refresh = Some(None);
                keychain_delete(origin).await;
                None
            }
            Err(TokenError::Unreachable(error)) => {
                log::warn!("{origin}: couldn't refresh: {error:#}");
                None
            }
        }
    }

    /// The server turned the access token down: forget it, so the next request refreshes.
    pub async fn invalidate(&self, origin: &str) {
        self.session(origin).await.lock().await.access = None;
    }

    pub async fn sign_out(&self, origin: &str) {
        let session = self.session(origin).await;
        let mut session = session.lock().await;
        session.access = None;
        session.refresh = Some(None);
        keychain_delete(origin).await;
    }

    /// Signs in through the browser: opens the server's sign-in page with `open`, waits for the browser to come back to
    /// the loopback address, and redeems the code. A new sign-in for the same server replaces one still waiting.
    pub async fn sign_in(
        self: &Arc<Self>,
        origin: &str,
        open: impl FnOnce(&str) -> Result<()> + Send + 'static,
    ) -> Result<()> {
        let this = self.clone();
        let origin = origin.to_owned();
        let task = tokio::spawn({
            let origin = origin.clone();
            async move { this.sign_in_now(&origin, open).await }
        });
        if let Some(previous) = self
            .sign_ins
            .lock()
            .await
            .insert(origin.clone(), task.abort_handle())
        {
            previous.abort();
        }

        match task.await {
            Ok(result) => result,
            Err(e) if e.is_cancelled() => Err(anyhow!("Replaced by a newer sign-in.")),
            Err(e) => Err(e.into()),
        }
    }

    async fn sign_in_now(&self, origin: &str, open: impl FnOnce(&str) -> Result<()>) -> Result<()> {
        let (listener, port) = bind_loopback().await?;
        let redirect_uri = format!("http://127.0.0.1:{port}/callback");
        let pkce = Pkce::new();
        let state = random_token();
        open(&authorize_url(origin, &redirect_uri, &pkce, &state))?;

        let code = tokio::time::timeout(SIGN_IN_TIMEOUT, wait_for_code(&listener, &state))
            .await
            .map_err(|_| anyhow!("Signing in took too long."))??;
        let form = [
            ("grant_type", "authorization_code"),
            ("code", code.as_str()),
            ("redirect_uri", redirect_uri.as_str()),
            ("client_id", CLIENT_ID),
            ("code_verifier", pkce.verifier.as_str()),
        ];
        let tokens = self.redeem(origin, &form).await.map_err(|e| match e {
            TokenError::Rejected(reason) => anyhow!("The server refused the sign-in: {reason}"),
            TokenError::Unreachable(e) => e,
        })?;
        let session = self.session(origin).await;
        store(origin, &mut *session.lock().await, tokens).await;
        Ok(())
    }

    async fn redeem(
        &self,
        origin: &str,
        form: &[(&str, &str)],
    ) -> Result<TokenResponse, TokenError> {
        let response = self
            .http
            .post(format!("{origin}/connect/token"))
            .form(form)
            .send()
            .await
            .map_err(|e| TokenError::Unreachable(e.into()))?;
        let status = response.status();
        if status.is_success() {
            return response
                .json()
                .await
                .map_err(|e| TokenError::Unreachable(e.into()));
        }
        let body = response.text().await.unwrap_or_default();
        if status.is_client_error() {
            let reason = serde_json::from_str::<serde_json::Value>(&body)
                .ok()
                .and_then(|v| {
                    v.get("error_description")
                        .or(v.get("error"))
                        .and_then(|d| d.as_str())
                        .map(str::to_owned)
                })
                .unwrap_or_else(|| status.to_string());
            Err(TokenError::Rejected(reason))
        } else {
            Err(TokenError::Unreachable(anyhow!("{status}")))
        }
    }
}

async fn store(origin: &str, session: &mut Session, tokens: TokenResponse) -> String {
    let lifetime = Duration::from_secs(tokens.expires_in.unwrap_or(900));
    session.access = Some((tokens.access_token.clone(), Instant::now() + lifetime));
    if let Some(refresh) = tokens.refresh_token {
        keychain_set(origin, &refresh).await;
        session.refresh = Some(Some(refresh));
    }
    tokens.access_token
}

async fn bind_loopback() -> Result<(TcpListener, u16)> {
    for port in PORTS {
        if let Ok(listener) = TcpListener::bind(("127.0.0.1", port)).await {
            return Ok((listener, port));
        }
    }
    bail!(
        "Ports {}–{} are all in use, so the browser can't hand the sign-in back. Close whatever is using them and try again.",
        PORTS[0],
        PORTS[2]
    )
}

/// Answers the browser's requests to the loopback address until one brings the code back.
async fn wait_for_code(listener: &TcpListener, state: &str) -> Result<String> {
    loop {
        let (mut stream, _) = listener.accept().await?;
        let mut buf = vec![0u8; 8192];
        let mut len = 0;
        while len < buf.len() {
            let n = stream.read(&mut buf[len..]).await?;
            if n == 0 {
                break;
            }
            len += n;
            if buf[..len].windows(4).any(|w| w == b"\r\n\r\n") {
                break;
            }
        }
        let head = String::from_utf8_lossy(&buf[..len]);
        let target = head
            .lines()
            .next()
            .and_then(|l| l.split_whitespace().nth(1))
            .unwrap_or("");
        let outcome = callback_outcome(target, state);
        let (status, page) = match &outcome {
            Some(Ok(_)) => (
                "200 OK",
                page(
                    "You're signed in",
                    "Go back to the Pinmeld app. You can close this tab.",
                ),
            ),
            Some(Err(e)) => ("400 Bad Request", page("Couldn't sign in", &e.to_string())),
            None => ("404 Not Found", page("Not found", "")),
        };
        let response = format!(
            "HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n{page}",
            page.len()
        );
        stream.write_all(response.as_bytes()).await.ok();
        stream.shutdown().await.ok();
        match outcome {
            Some(result) => return result,
            None => continue, // e.g. /favicon.ico
        }
    }
}

/// What a request to the loopback address means: None if it isn't the callback.
fn callback_outcome(target: &str, state: &str) -> Option<Result<String>> {
    let url = url::Url::parse(&format!("http://127.0.0.1{target}")).ok()?;
    if url.path() != "/callback" {
        return None;
    }
    let params: HashMap<_, _> = url.query_pairs().into_owned().collect();
    if params.get("state").map(String::as_str) != Some(state) {
        return Some(Err(anyhow!(
            "This sign-in wasn't started by the app. Try again from the app."
        )));
    }
    if let Some(error) = params.get("error") {
        let description = params.get("error_description").unwrap_or(error);
        return Some(Err(anyhow!("{description}")));
    }
    Some(
        params
            .get("code")
            .cloned()
            .context("The server didn't send a sign-in code."),
    )
}

fn page(title: &str, text: &str) -> String {
    let esc = |s: &str| {
        s.replace('&', "&amp;")
            .replace('<', "&lt;")
            .replace('>', "&gt;")
    };
    format!(
        "<!doctype html><meta charset=utf-8><title>{t}</title><style>body{{font:16px system-ui,sans-serif;display:grid;place-items:center;min-height:90vh;margin:0;color:#1d1d1f}}@media(prefers-color-scheme:dark){{body{{background:#161618;color:#ececf0}}}}main{{max-width:28rem;text-align:center}}</style><main><h1>{t}</h1><p>{x}</p></main>",
        t = esc(title),
        x = esc(text)
    )
}

// The keychain is reached synchronously (D-Bus, Security framework, Credential Manager), so off the async threads.
// If there is none (a Linux without a Secret Service), sign-ins last until the app quits.

pub(crate) async fn keychain_get(origin: &str) -> Option<String> {
    let origin = origin.to_owned();
    tokio::task::spawn_blocking(move || {
        keyring::Entry::new(KEYRING_SERVICE, &origin).and_then(|e| e.get_password())
    })
    .await
    .ok()?
    .map_err(|e| {
        if !matches!(e, keyring::Error::NoEntry) {
            log::warn!("keychain: {e}");
        }
    })
    .ok()
}

pub(crate) async fn keychain_set(origin: &str, secret: &str) {
    let (origin, secret) = (origin.to_owned(), secret.to_owned());
    let result = tokio::task::spawn_blocking(move || {
        keyring::Entry::new(KEYRING_SERVICE, &origin).and_then(|e| e.set_password(&secret))
    })
    .await;
    if let Ok(Err(e)) = result {
        log::warn!("keychain: couldn't keep the sign-in: {e}");
    }
}

pub(crate) async fn keychain_delete(origin: &str) {
    let origin = origin.to_owned();
    let _ = tokio::task::spawn_blocking(move || {
        keyring::Entry::new(KEYRING_SERVICE, &origin).and_then(|e| e.delete_credential())
    })
    .await;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pkce_challenge_is_the_unpadded_base64url_sha256_of_the_verifier() {
        // Worked out separately (Python hashlib + base64).
        assert_eq!(
            challenge_for("dBjftJeZ4CVP-mB92K27uhbUJU1p1r7wW1gFWFOEjXk"),
            "bwWFMyPfdG9qreDhH2lmftFx_dFeLDalzcT1gb_j68g"
        );
        let pkce = Pkce::new();
        assert_eq!(pkce.verifier.len(), 43);
        assert_eq!(pkce.challenge, challenge_for(&pkce.verifier));
    }

    #[test]
    fn authorize_url_asks_for_the_desktop_client_with_pkce() {
        let pkce = Pkce {
            verifier: "v".into(),
            challenge: "c".into(),
        };
        let url = url::Url::parse(&authorize_url(
            "https://p.example",
            "http://127.0.0.1:47831/callback",
            &pkce,
            "s",
        ))
        .unwrap();
        assert_eq!(url.path(), "/connect/authorize");
        let q: HashMap<_, _> = url.query_pairs().into_owned().collect();
        assert_eq!(q["client_id"], "pinmeld-desktop");
        assert_eq!(q["redirect_uri"], "http://127.0.0.1:47831/callback");
        assert_eq!(q["code_challenge_method"], "S256");
        assert_eq!(q["code_challenge"], "c");
        assert!(q["scope"].contains("offline_access"));
    }

    #[test]
    fn callback_takes_the_code_only_with_our_state() {
        assert_eq!(
            callback_outcome("/callback?code=abc&state=s1", "s1")
                .unwrap()
                .unwrap(),
            "abc"
        );
        assert!(
            callback_outcome("/callback?code=abc&state=other", "s1")
                .unwrap()
                .is_err()
        );
        assert!(
            callback_outcome("/callback?error=access_denied&state=s1", "s1")
                .unwrap()
                .is_err()
        );
        assert!(callback_outcome("/favicon.ico", "s1").is_none());
    }

    #[tokio::test]
    async fn the_browser_hands_the_code_back_to_the_loopback_address() {
        let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
        let port = listener.local_addr().unwrap().port();
        let browser = tokio::spawn(async move {
            for target in ["/favicon.ico", "/callback?code=the-code&state=s1"] {
                let mut s = tokio::net::TcpStream::connect(("127.0.0.1", port))
                    .await
                    .unwrap();
                s.write_all(format!("GET {target} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n").as_bytes())
                    .await
                    .unwrap();
                let mut out = String::new();
                s.read_to_string(&mut out).await.unwrap();
            }
        });
        assert_eq!(wait_for_code(&listener, "s1").await.unwrap(), "the-code");
        browser.await.unwrap();
    }
}

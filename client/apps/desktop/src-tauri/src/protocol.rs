//! `pinmeld-app://` — what a server's window loads. The page is the server's own viewer (from [`crate::cache`]), at the
//! app's origin, and its requests to /api go through here to the server with the person's access token added. So the
//! webview never holds a token or a cookie, and the server needs no CORS: to the page, the API is same-origin.

use anyhow::Result;
use std::sync::Arc;
use tauri::http::{Request, Response, StatusCode, header};
use tauri::{AppHandle, Emitter, Manager, UriSchemeResponder};

use crate::AppState;
use crate::servers::Server;

pub const SCHEME: &str = "pinmeld-app";

/// Where the app's pages live: WebView2 shows custom schemes as http://<scheme>.localhost.
pub fn app_base() -> &'static str {
    if cfg!(windows) {
        "http://pinmeld-app.localhost"
    } else {
        "pinmeld-app://localhost"
    }
}

/// Whether a URL is one of the app's own pages.
pub fn is_app_url(url: &url::Url) -> bool {
    url.scheme() == SCHEME
        || (url.scheme() == "http" && url.host_str() == Some("pinmeld-app.localhost"))
}

/// What a path at the app's origin is.
#[derive(Debug, PartialEq, Eq)]
enum Served {
    /// One of the viewer's built files: /assets/<name>, never changing.
    Asset,
    /// A file at the top of the viewer's build: /favicon.svg, /third-party-notices.txt.
    RootFile,
    /// One of the viewer's own pages (its routes have no dots): index.html.
    Page,
    /// Nothing the app serves. Above all hosted sites (/sites/…): their untrusted code must never run at the app's
    /// origin, where /api carries the person's token. Links to them open in the browser instead (see windows.rs).
    Refused,
}

/// Only the viewer's own files are fetched from the server and served as the app's; no other server path is.
fn served_as(path: &str) -> Served {
    let segments: Vec<&str> = path.trim_start_matches('/').split('/').collect();
    if segments
        .iter()
        .any(|s| *s == ".." || *s == "." || s.contains('\\'))
    {
        return Served::Refused;
    }
    match segments.as_slice() {
        ["assets", name] if !name.is_empty() => Served::Asset,
        [first, ..]
            if matches!(
                *first,
                "sites" | "connect" | ".well-known" | "health" | "openapi" | "assets"
            ) =>
        {
            Served::Refused
        }
        [name] if name.contains('.') => Served::RootFile,
        _ if segments.last().is_some_and(|last| last.contains('.')) => Served::Refused,
        _ => Served::Page,
    }
}

/// Request headers passed on to the server. Not cookies, Origin or the Sec-Fetch-* headers: the proxy is a client of its
/// own, with its own credentials.
fn forwards_request_header(name: &str) -> bool {
    matches!(
        name,
        "accept"
            | "accept-language"
            | "content-type"
            | "if-none-match"
            | "if-modified-since"
            | "range"
            | "cache-control"
    ) || name.starts_with("x-pinmeld-")
}

/// Response headers passed back to the page. Not cookies, nor what describes the connection to the server.
fn forwards_response_header(name: &str) -> bool {
    !matches!(
        name,
        "set-cookie"
            | "connection"
            | "keep-alive"
            | "transfer-encoding"
            | "content-length"
            | "content-encoding"
            | "strict-transport-security"
            | "alt-svc"
    )
}

pub fn handle(
    app: &AppHandle,
    label: &str,
    request: Request<Vec<u8>>,
    responder: UriSchemeResponder,
) {
    let (app, label) = (app.clone(), label.to_owned());
    tauri::async_runtime::spawn(async move {
        let response = respond(&app, &label, request).await.unwrap_or_else(|e| {
            log::warn!("{label}: {e:#}");
            text(
                StatusCode::BAD_GATEWAY,
                "text/plain; charset=utf-8",
                format!("{e:#}"),
            )
        });
        responder.respond(response);
    });
}

async fn respond(
    app: &AppHandle,
    label: &str,
    request: Request<Vec<u8>>,
) -> Result<Response<Vec<u8>>> {
    let state = app.state::<Arc<AppState>>().inner().clone();
    if label.starts_with("print-") {
        return Ok(print_page(&state, label, request.uri().path()));
    }
    let Some(server) = state.servers.lock().await.by_label(label) else {
        return Ok(text(
            StatusCode::NOT_FOUND,
            "text/plain",
            "Not a server window.".into(),
        ));
    };
    let path = request.uri().path().to_owned();
    let query = request.uri().query().unwrap_or("").to_owned();

    if path == "/api" || path.starts_with("/api/") {
        return proxy(&state, &server, request, true).await;
    }
    match path.as_str() {
        "/__desktop/minimize" | "/__desktop/maximize" | "/__desktop/close" => {
            if let Some(window) = app.get_webview_window(label) {
                let _ = match path.as_str() {
                    "/__desktop/minimize" => window.minimize(),
                    "/__desktop/maximize" if window.is_maximized().unwrap_or(false) => {
                        window.unmaximize()
                    }
                    "/__desktop/maximize" => window.maximize(),
                    _ => window.close(),
                };
            }
            return Ok(Response::builder()
                .status(StatusCode::NO_CONTENT)
                .body(Vec::new())?);
        }
        "/auth/login" => return Ok(sign_in(app, &state, &server, label, &query)),
        "/auth/logout" => {
            state.auth.sign_out(&server.origin).await;
            return Ok(Response::builder()
                .status(StatusCode::NO_CONTENT)
                .body(Vec::new())?);
        }
        p if p.starts_with("/auth/") => return proxy(&state, &server, request, false).await,
        _ => {}
    }

    let (file, immutable) = match served_as(&path) {
        Served::Asset => (path.as_str(), true),
        Served::RootFile => (path.as_str(), false),
        Served::Page => ("/index.html", false),
        Served::Refused => {
            return Ok(text(
                StatusCode::NOT_FOUND,
                "text/plain",
                "Not found.".into(),
            ));
        }
    };
    let is_file = file != "/index.html";
    let file_is_page = !is_file;
    // A newer viewer on the server: the window offers to load it. A page loading now is the newest one known.
    if file_is_page && let Ok(mut updated) = state.updated.lock() {
        updated.remove(label);
    }
    let (update_app, update_label, update_state) = (app.clone(), label.to_owned(), state.clone());
    let changed = move || {
        if file_is_page {
            if let Ok(mut updated) = update_state.updated.lock() {
                updated.insert(update_label.clone());
            }
            let _ = update_app.emit_to(
                tauri::EventTarget::webview_window(&update_label),
                "pinmeld://viewer-updated",
                (),
            );
        }
    };
    let cached = match state.cache.get(&server, file, immutable, changed).await {
        Ok(Ok(cached)) => cached,
        Ok(Err(status)) => {
            return Ok(text(
                StatusCode::from_u16(status)?,
                "text/plain",
                "Not found.".into(),
            ));
        }
        Err(e) if !is_file => return Ok(offline_page(&server, &e)),
        Err(e) => return Err(e),
    };
    let mut response = Response::builder().header(header::CONTENT_TYPE, &cached.meta.content_type);
    if immutable {
        response = response.header(header::CACHE_CONTROL, "public, max-age=31536000, immutable");
    } else {
        response = response.header(header::CACHE_CONTROL, "no-cache");
    }
    if let Some(csp) = &cached.meta.csp {
        response = response.header("content-security-policy", desktop_csp(csp, &server.origin));
    }
    Ok(response.body(cached.body)?)
}

async fn proxy(
    state: &AppState,
    server: &Server,
    request: Request<Vec<u8>>,
    with_token: bool,
) -> Result<Response<Vec<u8>>> {
    let target = format!(
        "{}{}",
        server.origin,
        request.uri().path_and_query().map_or("/", |p| p.as_str())
    );
    let method = reqwest::Method::from_bytes(request.method().as_str().as_bytes())?;
    for attempt in 0..2 {
        let token = if with_token {
            state.auth.access_token(&server.origin).await
        } else {
            None
        };
        let mut outgoing = state.http.request(method.clone(), &target);
        for (name, value) in request.headers() {
            if forwards_request_header(name.as_str()) {
                outgoing = outgoing.header(name.as_str(), value.as_bytes());
            }
        }
        if let Some(token) = &token {
            outgoing = outgoing.bearer_auth(token);
        }
        let incoming = match outgoing.body(request.body().clone()).send().await {
            Ok(r) => r,
            Err(e) => {
                log::info!("{}: {e:#}", server.origin);
                let body = serde_json::json!({ "title": format!("Can't reach {}. Check your connection.", server.name) }).to_string();
                return Ok(text(
                    StatusCode::BAD_GATEWAY,
                    "application/problem+json",
                    body,
                ));
            }
        };
        if incoming.status() == reqwest::StatusCode::UNAUTHORIZED && token.is_some() && attempt == 0
        {
            state.auth.invalidate(&server.origin).await;
            continue;
        }
        let mut response = Response::builder().status(incoming.status().as_u16());
        for (name, value) in incoming.headers() {
            if forwards_response_header(name.as_str()) {
                response = response.header(name.as_str(), value.as_bytes());
            }
        }
        return Ok(response.body(incoming.bytes().await?.to_vec())?);
    }
    unreachable!("the second attempt always returns")
}

/// The viewer's sign-in buttons lead here. Sign-in happens in the browser; the window shows where it's waiting and goes
/// back to where it was once it's done.
fn sign_in(
    app: &AppHandle,
    state: &Arc<AppState>,
    server: &Server,
    label: &str,
    query: &str,
) -> Response<Vec<u8>> {
    let return_to = url::form_urlencoded::parse(query.as_bytes())
        .find(|(k, _)| k == "returnUrl")
        .map(|(_, v)| v.into_owned())
        .filter(|v| v.starts_with('/') && !v.starts_with("//") && !v.starts_with("/auth/"))
        .unwrap_or_else(|| "/".into());
    let retry = format!(
        "/auth/login?returnUrl={}",
        url::form_urlencoded::byte_serialize(return_to.as_bytes()).collect::<String>()
    );
    let (app, state, server, label) =
        (app.clone(), state.clone(), server.clone(), label.to_owned());
    let name = server.name.clone();
    let bar = title_bar(&server);
    tauri::async_runtime::spawn(async move {
        let opener = app.clone();
        let open = move |url: &str| -> Result<()> {
            use tauri_plugin_opener::OpenerExt;
            opener.opener().open_url(url, None::<&str>)?;
            Ok(())
        };
        match state.auth.sign_in(&server.origin, open).await {
            Ok(()) => {
                if let Some(window) = app.get_webview_window(&label) {
                    if let Ok(url) = format!("{}{return_to}", app_base()).parse() {
                        let _ = window.navigate(url);
                    }
                    let _ = window.set_focus();
                }
            }
            Err(e) => {
                log::info!("{}: sign-in: {e:#}", server.origin);
                if let Some(window) = app.get_webview_window(&label) {
                    let message = serde_json::to_string(&format!("{e:#}")).unwrap_or_default();
                    let _ = window.eval(format!("document.getElementById('status')&&(document.getElementById('status').textContent={message})"));
                }
            }
        }
    });
    let body = format!(
        r#"<!doctype html><meta charset=utf-8><title>Signing in</title><style>{STYLE}</style>{bar}<main>
<h1>Finish signing in in your browser</h1>
<p>Your browser opened {name}'s sign-in page. Once you've signed in there, you'll be brought back here.</p>
<p id=status role=status></p>
<p><a href="{retry}" autofocus>Open the sign-in page again</a> · <a href="/">Cancel</a></p></main>"#,
        name = escape(&name),
        retry = escape(&retry),
    );
    text(StatusCode::OK, "text/html; charset=utf-8", body)
}

/// Exported pages shown in a print window (see [crate::windows::print_page]): only that page, and no script of any
/// kind runs in it, whatever the export holds.
const PRINT_CSP: &str = "default-src 'none'; img-src data: blob: https: http:; style-src 'unsafe-inline'; font-src data:; media-src data:; form-action 'none'; base-uri 'none'";

fn print_page(state: &AppState, label: &str, path: &str) -> Response<Vec<u8>> {
    let html = (path == "/__desktop/print")
        .then(|| state.prints.lock().ok()?.get(label).cloned())
        .flatten();
    match html {
        Some(html) => Response::builder()
            .header(header::CONTENT_TYPE, "text/html; charset=utf-8")
            .header("content-security-policy", PRINT_CSP)
            .body(html.into_bytes())
            .unwrap_or_default(),
        None => text(StatusCode::NOT_FOUND, "text/plain", "Not found.".into()),
    }
}

fn offline_page(server: &Server, error: &anyhow::Error) -> Response<Vec<u8>> {
    let body = format!(
        r#"<!doctype html><meta charset=utf-8><title>Can't reach {name}</title><style>{STYLE}</style>{bar}<main>
<h1>Can't reach {name}</h1><p>The app hasn't opened this server before, so it needs to load it once while online.</p>
<p><small>{error}</small></p><p><a href="/" autofocus>Try again</a></p></main>"#,
        name = escape(&server.name),
        error = escape(&format!("{error:#}")),
        bar = title_bar(server),
    );
    text(
        StatusCode::SERVICE_UNAVAILABLE,
        "text/html; charset=utf-8",
        body,
    )
}

/// The app's own pages' title bar, when the window has no native one: something to drag it by, and (except on a Mac,
/// which keeps its traffic lights) minimise, maximise and close.
fn title_bar(server: &Server) -> String {
    if !server.own_title_bar {
        return String::new();
    }
    let buttons = if cfg!(target_os = "macos") {
        String::new()
    } else {
        ["minimize:–:Minimise", "maximize:▢:Maximise", "close:✕:Close"]
            .iter()
            .map(|b| {
                let mut parts = b.split(':');
                let (action, glyph, title) = (parts.next().unwrap_or(""), parts.next().unwrap_or(""), parts.next().unwrap_or(""));
                format!(r#"<button title="{title}" aria-label="{title}" onclick="fetch('/__desktop/{action}')">{glyph}</button>"#)
            })
            .collect()
    };
    format!(
        r#"<header class=bar style="padding-left:{pad}px" data-tauri-drag-region><span data-tauri-drag-region>{name} — Pinmeld</span><span>{buttons}</span></header>"#,
        name = escape(&server.name),
        pad = if cfg!(target_os = "macos") { 84 } else { 16 }
    )
}

const STYLE: &str = "body{font:16px system-ui,sans-serif;display:grid;place-items:center;min-height:90vh;margin:0;color:#1d1d1f}@media(prefers-color-scheme:dark){body{background:#161618;color:#ececf0}a{color:#9db4ff}}main{max-width:32rem;padding:2rem}.bar{position:fixed;inset:0 0 auto;height:40px;display:flex;align-items:center;justify-content:space-between;padding:0 0 0 16px;font-size:13px;opacity:.8;user-select:none}.bar button{font:inherit;width:44px;height:40px;border:0;background:none;color:inherit;cursor:pointer}.bar button:hover{background:#8883}.bar button:last-child:hover{background:#d4442e;color:#fff}";

fn escape(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
}

fn text(status: StatusCode, content_type: &str, body: String) -> Response<Vec<u8>> {
    Response::builder()
        .status(status)
        .header(header::CONTENT_TYPE, content_type)
        .header(header::CACHE_CONTROL, "no-store")
        .body(body.into_bytes())
        .expect("a valid response")
}

/// The viewer's CSP, plus a connect-src that lets it open the live-editing WebSocket straight to the server (the one
/// connection that can't go through this protocol).
/// Where Tauri's IPC goes (the viewer's window buttons use it): a scheme of its own, or http://ipc.localhost on Windows.
const IPC: &str = "ipc: http://ipc.localhost";

pub fn desktop_csp(csp: &str, server_origin: &str) -> String {
    let socket = server_origin
        .replacen("https://", "wss://", 1)
        .replacen("http://", "ws://", 1);
    let mut directives: Vec<String> = csp
        .split(';')
        .map(|d| d.trim().to_owned())
        .filter(|d| !d.is_empty())
        .collect();
    match directives
        .iter_mut()
        .find(|d| d.split_whitespace().next() == Some("connect-src"))
    {
        Some(connect) => connect.push_str(&format!(" {socket} {IPC}")),
        None => directives.push(format!("connect-src 'self' {socket} {IPC}")),
    }
    directives.join("; ")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn csp_lets_the_page_reach_only_the_servers_websocket() {
        let csp = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'";
        assert_eq!(
            desktop_csp(csp, "https://p.example"),
            "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; connect-src 'self' wss://p.example ipc: http://ipc.localhost"
        );
        assert_eq!(
            desktop_csp("connect-src 'self';", "http://localhost:8080"),
            "connect-src 'self' ws://localhost:8080 ipc: http://ipc.localhost"
        );
    }

    #[test]
    fn passes_on_no_credentials_of_the_page() {
        for name in [
            "cookie",
            "origin",
            "referer",
            "sec-fetch-site",
            "authorization",
            "host",
        ] {
            assert!(!forwards_request_header(name), "{name}");
        }
        for name in [
            "content-type",
            "accept",
            "x-pinmeld-csrf",
            "x-pinmeld-upload-token",
            "if-none-match",
        ] {
            assert!(forwards_request_header(name), "{name}");
        }
        assert!(!forwards_response_header("set-cookie"));
        assert!(forwards_response_header("retry-after"));
    }

    #[test]
    fn serves_only_the_viewers_own_files_never_a_hosted_site() {
        assert_eq!(served_as("/assets/App-1.js"), Served::Asset);
        assert_eq!(served_as("/favicon.svg"), Served::RootFile);
        assert_eq!(served_as("/"), Served::Page);
        assert_eq!(served_as("/orgs/1/docs/2"), Served::Page);
        assert_eq!(served_as("/sites/evil/index.html"), Served::Refused);
        assert_eq!(served_as("/sites/evil/"), Served::Refused);
        assert_eq!(served_as("/sites/evil/app.js"), Served::Refused);
        assert_eq!(
            served_as("/assets/x/../../sites/evil/index.html"),
            Served::Refused
        );
        assert_eq!(served_as("/assets/nested/file.js"), Served::Refused);
        assert_eq!(served_as("/orgs/1/evil.html"), Served::Refused);
        assert_eq!(
            served_as("/.well-known/openid-configuration"),
            Served::Refused
        );
    }

    #[test]
    fn print_windows_never_run_scripts() {
        assert!(PRINT_CSP.starts_with("default-src 'none';"));
        assert!(!PRINT_CSP.contains("script-src"));
        assert!(!PRINT_CSP.contains("connect-src"));
        assert!(!PRINT_CSP.contains("unsafe-eval"));
    }

    #[test]
    fn knows_its_own_pages() {
        assert!(is_app_url(
            &"pinmeld-app://localhost/orgs/1".parse().unwrap()
        ));
        assert!(is_app_url(
            &"http://pinmeld-app.localhost/".parse().unwrap()
        ));
        assert!(!is_app_url(
            &"https://pinmeld-app.localhost.evil.example/"
                .parse()
                .unwrap()
        ));
        assert!(!is_app_url(&"https://p.example/".parse().unwrap()));
    }
}

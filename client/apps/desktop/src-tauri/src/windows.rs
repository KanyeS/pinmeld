//! Windows: the launcher (pick or add a server), and one window per server showing that server's viewer.

use anyhow::Result;
use tauri::webview::{DownloadEvent, NewWindowResponse, PageLoadEvent};
use tauri::{AppHandle, Manager, WebviewUrl, WebviewWindowBuilder};
use tauri_plugin_opener::OpenerExt;

use crate::protocol::{app_base, is_app_url};
use crate::servers::Server;

pub const LAUNCHER: &str = "launcher";

pub fn show_launcher(app: &AppHandle) -> Result<()> {
    if let Some(window) = app.get_webview_window(LAUNCHER) {
        window.show()?;
        window.set_focus()?;
        return Ok(());
    }
    WebviewWindowBuilder::new(app, LAUNCHER, WebviewUrl::App("index.html".into()))
        .title("Pinmeld")
        .inner_size(520.0, 560.0)
        .min_inner_size(420.0, 420.0)
        .center()
        .build()?;
    Ok(())
}

/// Brings the app forward: the window of the server used last, any window, or the start (launched again, the tray,
/// the global shortcut).
pub fn bring_forward(app: &AppHandle) {
    let state = app
        .state::<std::sync::Arc<crate::AppState>>()
        .inner()
        .clone();
    let last = tauri::async_runtime::block_on(async { state.servers.lock().await.last() });
    let window = last
        .and_then(|server| app.get_webview_window(&server.label()))
        .or_else(|| app.webview_windows().into_values().next());
    match window {
        Some(window) => {
            let _ = window.unminimize();
            let _ = window.show();
            let _ = window.set_focus();
        }
        None => {
            if let Err(e) = crate::open_start(app) {
                log::error!("{e:#}");
            }
        }
    }
}

/// Prints an exported page (a doc, board or kanban as PDF) in a window of its own, for macOS, where WebKit won't print
/// from the hidden frame the viewer uses. The page is the viewer's, served by the protocol without scripts (see
/// [crate::protocol]), and the window can do nothing but show it: links go to the browser.
pub fn print_page(app: &AppHandle, title: &str, html: String) -> Result<()> {
    let label = format!("print-{:016x}", rand::random::<u64>());
    let state = app
        .state::<std::sync::Arc<crate::AppState>>()
        .inner()
        .clone();
    state
        .prints
        .lock()
        .map_err(|_| anyhow::anyhow!("poisoned"))?
        .insert(label.clone(), html);
    let title: String = title
        .chars()
        .filter(|c| !c.is_control())
        .take(120)
        .collect();
    let nav_app = app.clone();
    let window = WebviewWindowBuilder::new(
        app,
        &label,
        WebviewUrl::CustomProtocol(format!("{}/__desktop/print", app_base()).parse()?),
    )
    .title(format!("{title} — Print"))
    .inner_size(820.0, 1000.0)
    .on_navigation(move |url| {
        if is_app_url(url) {
            return true;
        }
        if matches!(url.scheme(), "https" | "http" | "mailto") {
            let _ = nav_app.opener().open_url(url.as_str(), None::<&str>);
        }
        false
    })
    .on_new_window(|_, _| NewWindowResponse::Deny)
    .on_page_load(|window, payload| {
        if payload.event() == PageLoadEvent::Finished {
            let _ = window.print();
        }
    })
    .build()?;
    let forget = state.clone();
    window.on_window_event(move |event| {
        if let tauri::WindowEvent::Destroyed = event
            && let Ok(mut prints) = forget.prints.lock()
        {
            prints.remove(&label);
        }
    });
    Ok(())
}

/// Where a link from a server's page goes.
#[derive(Debug, PartialEq, Eq)]
pub enum Destination {
    /// One of the app's own pages (or a blob:/data: URL the page made, e.g. an export being saved).
    Stay,
    /// A page on the server itself: shown in the app, at this path.
    InApp(String),
    /// Anywhere else: the person's browser, at this address.
    Browser(String),
}

/// The server's API, auth and hosted sites stay in the browser even though they're on the server: they're not the
/// viewer's pages, and hosted sites must never run inside the app.
pub fn destination(url: &url::Url, server: &Server) -> Destination {
    if is_app_url(url) {
        // A relative link to a hosted site (or the server's API) resolves to the app's origin: send it to the server,
        // in the browser, where the site's sandbox applies. The protocol refuses these paths too.
        let path = url.path();
        let server_only = ["/sites", "/api", "/connect", "/.well-known"]
            .iter()
            .any(|p| path == *p || path.starts_with(&format!("{p}/")));
        if server_only {
            let mut on_server = format!("{}{path}", server.origin);
            if let Some(q) = url.query() {
                on_server.push('?');
                on_server.push_str(q);
            }
            return Destination::Browser(on_server);
        }
        return Destination::Stay;
    }
    if matches!(url.scheme(), "blob" | "data" | "about") {
        return Destination::Stay;
    }
    if url.origin().ascii_serialization() == server.origin {
        let path = url.path();
        let outside = ["/api", "/auth", "/connect", "/sites", "/.well-known"]
            .iter()
            .any(|p| path == *p || path.starts_with(&format!("{p}/")));
        if !outside {
            let mut in_app = path.to_owned();
            if let Some(q) = url.query() {
                in_app.push('?');
                in_app.push_str(q);
            }
            if let Some(f) = url.fragment() {
                in_app.push('#');
                in_app.push_str(f);
            }
            return Destination::InApp(in_app);
        }
    }
    Destination::Browser(url.to_string())
}

/// What runs in the page before the viewer's own scripts (@pinmeld/docs/host reads it).
fn host_script(server: &Server) -> String {
    let platform = if cfg!(target_os = "macos") {
        "macos"
    } else if cfg!(windows) {
        "windows"
    } else {
        "linux"
    };
    let host = serde_json::json!({ "serverOrigin": server.origin, "platform": platform, "version": env!("CARGO_PKG_VERSION") });
    format!(
        "Object.defineProperty(window,'__PINMELD_DESKTOP__',{{value:Object.freeze({host}),configurable:false}});"
    )
}

/// Opens (or brings forward) a server's window, at `path` if given.
pub fn open_server(app: &AppHandle, server: &Server, path: Option<&str>) -> Result<()> {
    let label = server.label();
    if let Some(window) = app.get_webview_window(&label) {
        if let Some(path) = path {
            window.navigate(format!("{}{path}", app_base()).parse()?)?;
        }
        window.unminimize()?;
        window.show()?;
        window.set_focus()?;
        return Ok(());
    }

    let start: url::Url = format!("{}{}", app_base(), path.unwrap_or("/")).parse()?;
    let (nav_app, nav_server, nav_label) = (app.clone(), server.clone(), label.clone());
    let (new_app, new_server, new_label) = (app.clone(), server.clone(), label.clone());
    let mut builder = WebviewWindowBuilder::new(app, &label, WebviewUrl::CustomProtocol(start))
        .title(format!("{} — Pinmeld", server.name))
        .inner_size(1280.0, 840.0)
        .min_inner_size(640.0, 480.0)
        // Shown once the page has loaded, so it doesn't flash white first.
        .visible(false)
        .initialization_script(host_script(server))
        .on_navigation(move |url| follow(&nav_app, &nav_server, &nav_label, url))
        .on_new_window(move |url, _| {
            if is_app_url(&url) && destination(&url, &new_server) == Destination::Stay {
                // Ctrl/Cmd+click (or Shift+click) on one of the viewer's links: that page in the browser, on the
                // server, as a browser would open it in a new tab.
                let page = format!("{}{}", new_server.origin, crate::links::path_of(&url));
                if let Err(e) = new_app.opener().open_url(&page, None::<&str>) {
                    log::warn!("couldn't open {page}: {e}");
                }
            } else {
                follow(&new_app, &new_server, &new_label, &url);
            }
            NewWindowResponse::Deny
        })
        // Files dropped on the page reach it (Tauri's own handler would take them on Windows); the app has no use for
        // them itself.
        .disable_drag_drop_handler()
        .on_page_load(|window, payload| {
            if payload.event() == PageLoadEvent::Finished && !window.is_visible().unwrap_or(true) {
                let _ = window.show();
                let _ = window.set_focus();
            }
        })
        .on_download(|webview, event| {
            if let DownloadEvent::Requested { url, destination } = event
                && let Ok(folder) = webview.app_handle().path().download_dir()
            {
                let name = destination
                    .file_name()
                    .map(|n| n.to_string_lossy().into_owned())
                    .filter(|n| !n.is_empty())
                    .unwrap_or_else(|| {
                        url.path_segments()
                            .and_then(|mut s| s.next_back())
                            .unwrap_or("download")
                            .to_owned()
                    });
                *destination = unused_path(&folder, &name);
            }
            true
        });

    if server.own_title_bar {
        builder = own_title_bar(builder);
    }

    // Each server's localStorage, IndexedDB and cache kept apart.
    #[cfg(not(target_os = "macos"))]
    {
        builder = builder.data_directory(
            app.path()
                .app_local_data_dir()?
                .join("webviews")
                .join(&server.id),
        );
    }
    #[cfg(target_os = "macos")]
    {
        let mut id = [0u8; 16];
        for (i, b) in server.id.bytes().take(16).enumerate() {
            id[i] = b;
        }
        builder = builder.data_store_identifier(id);
    }
    builder.build()?;
    Ok(())
}

/// Where the viewer's top bar is the title bar. On a Mac the window keeps its traffic lights, over the bar's left end
/// (the viewer leaves room); elsewhere the window has no frame at all and the viewer draws minimise, maximise and close.
fn own_title_bar<'a>(
    builder: WebviewWindowBuilder<'a, tauri::Wry, AppHandle>,
) -> WebviewWindowBuilder<'a, tauri::Wry, AppHandle> {
    #[cfg(target_os = "macos")]
    {
        builder
            .title_bar_style(tauri::TitleBarStyle::Overlay)
            .hidden_title(true)
            // In the middle of the viewer's 56px bar.
            .traffic_light_position(tauri::LogicalPosition::new(18.0, 22.0))
    }
    #[cfg(not(target_os = "macos"))]
    {
        builder.decorations(false)
    }
}

/// The same, for a window that's already open (the first time its viewer draws the bar).
pub fn use_own_title_bar(window: &tauri::WebviewWindow) -> Result<()> {
    #[cfg(target_os = "macos")]
    {
        window.set_title_bar_style(tauri::TitleBarStyle::Overlay)?;
        window.set_title("")?;
    }
    #[cfg(windows)]
    window.set_decorations(false)?;
    // GTK only tells a Wayland compositor (KWin, for one) about decorations when the window is mapped: hide it, drop
    // them, show it again. Once per server; after that the window opens without them.
    #[cfg(all(not(target_os = "macos"), not(windows)))]
    {
        window.hide()?;
        window.set_decorations(false)?;
        window.show()?;
        window.set_focus()?;
    }
    Ok(())
}

/// Lets a navigation happen, or sends it where it belongs instead.
fn follow(app: &AppHandle, server: &Server, label: &str, url: &url::Url) -> bool {
    match destination(url, server) {
        Destination::Stay => true,
        Destination::InApp(path) => {
            if let (Some(window), Ok(target)) = (
                app.get_webview_window(label),
                format!("{}{path}", app_base()).parse(),
            ) {
                let _ = window.navigate(target);
            }
            false
        }
        Destination::Browser(target) => {
            if let Err(e) = app.opener().open_url(&target, None::<&str>) {
                log::warn!("couldn't open {url}: {e}");
            }
            false
        }
    }
}

/// `name` in `folder`, or "name (2).ext" and so on if that's taken.
fn unused_path(folder: &std::path::Path, name: &str) -> std::path::PathBuf {
    let name = std::path::Path::new(name)
        .file_name()
        .map(|n| n.to_string_lossy().into_owned())
        .unwrap_or_else(|| "download".into());
    let candidate = folder.join(&name);
    if !candidate.exists() {
        return candidate;
    }
    let path = std::path::Path::new(&name);
    let stem = path
        .file_stem()
        .map(|s| s.to_string_lossy().into_owned())
        .unwrap_or_default();
    let ext = path
        .extension()
        .map(|e| format!(".{}", e.to_string_lossy()))
        .unwrap_or_default();
    (2..)
        .map(|n| folder.join(format!("{stem} ({n}){ext}")))
        .find(|p| !p.exists())
        .expect("a free name")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn d(url: &str) -> Destination {
        destination(
            &url.parse().unwrap(),
            &Server::new("https://p.example".into()),
        )
    }

    #[test]
    fn viewer_links_on_the_server_open_in_the_app_and_the_rest_in_the_browser() {
        assert_eq!(d("pinmeld-app://localhost/orgs/1"), Destination::Stay);
        // Hosted sites never open in the app, even by a relative link.
        assert_eq!(
            d("pinmeld-app://localhost/sites/evil/index.html"),
            Destination::Browser("https://p.example/sites/evil/index.html".into())
        );
        assert_eq!(
            d("http://pinmeld-app.localhost/sites/evil/?x=1"),
            Destination::Browser("https://p.example/sites/evil/?x=1".into())
        );
        assert_eq!(d("blob:pinmeld-app://localhost/123"), Destination::Stay);
        assert_eq!(
            d("https://p.example/orgs/1/docs/2?x=1#h"),
            Destination::InApp("/orgs/1/docs/2?x=1#h".into())
        );
        assert_eq!(d("https://p.example/"), Destination::InApp("/".into()));
        assert!(matches!(
            d("https://p.example/sites/demo/"),
            Destination::Browser(_)
        ));
        assert!(matches!(
            d("https://p.example/api/files/1"),
            Destination::Browser(_)
        ));
        assert!(matches!(
            d("https://p.example/auth/login"),
            Destination::Browser(_)
        ));
        assert!(matches!(
            d("https://p.example.evil.example/orgs/1"),
            Destination::Browser(_)
        ));
        assert!(matches!(
            d("http://p.example/orgs/1"),
            Destination::Browser(_)
        ));
        assert!(matches!(d("https://github.com/x"), Destination::Browser(_)));
    }

    #[test]
    fn downloads_never_overwrite() {
        let dir = std::env::temp_dir().join(format!("pinmeld-dl-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        assert_eq!(unused_path(&dir, "Plan.md"), dir.join("Plan.md"));
        std::fs::write(dir.join("Plan.md"), "").unwrap();
        assert_eq!(unused_path(&dir, "Plan.md"), dir.join("Plan (2).md"));
        assert_eq!(unused_path(&dir, "../../etc/passwd"), dir.join("passwd"));
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn tells_the_viewer_which_server_it_is() {
        let script = host_script(&Server::new("https://p.example".into()));
        assert!(script.contains(r#""serverOrigin":"https://p.example""#));
    }
}

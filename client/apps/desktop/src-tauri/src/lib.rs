//! Pinmeld for the desktop: each Pinmeld server's viewer and docs in a window of its own, signed in once, opening at
//! once from a local copy. See the modules for the parts: [servers], [auth], [cache], [protocol], [windows], [links].

mod assistant;
mod auth;
mod cache;
mod claude;
mod links;
mod open_model;
mod protocol;
mod servers;
mod tray;
mod updates;
mod windows;

use std::sync::Arc;
use std::time::Duration;
use tauri::{AppHandle, Emitter, Manager};
use tauri_plugin_deep_link::DeepLinkExt;
use tauri_plugin_global_shortcut::{GlobalShortcutExt, ShortcutState};
use tauri_plugin_opener::OpenerExt;
use tokio::sync::Mutex;

use servers::{Server, ServerStore};

pub struct AppState {
    pub servers: Mutex<ServerStore>,
    /// The model the viewer's chat uses on this computer (the launcher sets it).
    pub assistant: Mutex<assistant::AssistantStore>,
    pub auth: Arc<auth::Auth>,
    pub cache: Arc<cache::AssetCache>,
    pub http: reqwest::Client,
    /// Windows whose server has a newer viewer than the one they have open (by label).
    pub updated: std::sync::Mutex<std::collections::HashSet<String>>,
    /// A link to a server that hasn't been added, until the launcher shows it.
    pub pending_link: std::sync::Mutex<Option<links::Pending>>,
    /// Exported pages waiting in print windows (by label).
    pub prints: std::sync::Mutex<std::collections::HashMap<String, String>>,
    /// A server whose page asked to use Claude Code, until the launcher shows the question (by id).
    pub claude_request: std::sync::Mutex<Option<String>>,
    /// A newer version of the app, once one is found (see [updates]).
    pub update: std::sync::Mutex<Option<updates::Ready>>,
}

pub(crate) fn state(app: &AppHandle) -> Arc<AppState> {
    app.state::<Arc<AppState>>().inner().clone()
}

type CommandResult<T> = Result<T, String>;

#[tauri::command]
async fn list_servers(state: tauri::State<'_, Arc<AppState>>) -> CommandResult<Vec<Server>> {
    Ok(state.servers.lock().await.list())
}

/// Adds a server once it has checked that the address is a Pinmeld server.
#[tauri::command]
async fn add_server(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    address: String,
) -> CommandResult<Server> {
    let origin = servers::normalize_origin(&address).map_err(|e| e.to_string())?;
    let unreachable =
        |_| format!("Couldn't reach {origin}. Check the address and your connection.");
    let response = state
        .http
        .get(format!("{origin}/.well-known/openid-configuration"))
        .send()
        .await
        .map_err(unreachable)?;
    let config: serde_json::Value = response
        .json()
        .await
        .map_err(|_| format!("{origin} doesn't look like a Pinmeld server."))?;
    let authorizes = config
        .get("authorization_endpoint")
        .and_then(|v| v.as_str())
        .is_some_and(|e| e.starts_with(&origin));
    if !authorizes {
        return Err(format!("{origin} doesn't look like a Pinmeld server."));
    }
    let mut servers = state.servers.lock().await;
    let server = servers
        .add(Server::new(origin))
        .map_err(|e| e.to_string())?;
    tray::refresh(&app, &servers.list());
    Ok(server)
}

#[tauri::command]
async fn remove_server(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    id: String,
) -> CommandResult<()> {
    let Some(server) = state.servers.lock().await.get(&id) else {
        return Ok(());
    };
    if let Some(window) = app.get_webview_window(&server.label()) {
        let _ = window.destroy();
    }
    state.auth.sign_out(&server.origin).await;
    state.cache.clear(&server);
    let mut servers = state.servers.lock().await;
    servers.remove(&id).map_err(|e| e.to_string())?;
    tray::refresh(&app, &servers.list());
    Ok(())
}

/// Opens a server's window; at `path` when the launcher adds a server from a link.
#[tauri::command]
async fn open_server(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    id: String,
    path: Option<String>,
) -> CommandResult<()> {
    let server = state
        .servers
        .lock()
        .await
        .get(&id)
        .ok_or("No such server.")?;
    state
        .servers
        .lock()
        .await
        .set_last(&id)
        .map_err(|e| e.to_string())?;
    // The path came from a link: it goes where a click on it in the server's window would.
    let page = path
        .filter(|p| p.starts_with('/') && !p.starts_with("//"))
        .and_then(|p| url::Url::parse(&format!("{}{p}", server.origin)).ok());
    let path = match page.map(|page| windows::destination(&page, &server)) {
        Some(windows::Destination::InApp(path)) => Some(path),
        Some(windows::Destination::Browser(address)) => {
            let _ = app.opener().open_url(address, None::<&str>);
            None
        }
        _ => None,
    };
    windows::open_server(&app, &server, path.as_deref()).map_err(|e| e.to_string())?;
    if let Some(launcher) = app.get_webview_window(windows::LAUNCHER) {
        let _ = launcher.close();
    }
    Ok(())
}

/// The server's viewer has drawn the window's title bar: from now on its window has no native one.
#[tauri::command]
async fn use_own_title_bar(
    window: tauri::WebviewWindow,
    state: tauri::State<'_, Arc<AppState>>,
) -> CommandResult<()> {
    let mut servers = state.servers.lock().await;
    let Some(server) = servers.by_label(window.label()) else {
        return Ok(());
    };
    if servers
        .set_own_title_bar(&server.id)
        .map_err(|e| e.to_string())?
    {
        windows::use_own_title_bar(&window).map_err(|e| e.to_string())?;
    }
    Ok(())
}

/// Whether the server has a newer viewer than the one in this window. Asked by the viewer once it listens for the
/// news, which may have come before it was ready to hear it.
#[tauri::command]
fn viewer_updated(window: tauri::WebviewWindow, state: tauri::State<'_, Arc<AppState>>) -> bool {
    state
        .updated
        .lock()
        .is_ok_and(|updated| updated.contains(window.label()))
}

/// Brings Pinmeld forward from any app.
const SUMMON: &str = "CommandOrControl+Alt+P";

/// The largest exported page the app prints (pictures are inside it, as data).
const MAX_PRINT: usize = 64 * 1024 * 1024;

/// Prints an exported page for a server's window, on macOS (see [windows::print_page]).
#[tauri::command]
fn print_html(app: AppHandle, title: String, html: String) -> CommandResult<()> {
    if html.len() > MAX_PRINT {
        return Err("That's too big to print.".into());
    }
    windows::print_page(&app, &title, html).map_err(|e| e.to_string())
}

/// The link to a server that hasn't been added, for the launcher to ask about (once).
/* ---------------------------------------------------------------- Claude (claude.rs) */

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct ClaudeStatus {
    /// The person allowed this server to use the chat on this computer (in the launcher).
    allowed: bool,
    /// Ready to chat: Claude Code's version, or the open model and where it runs; None when it can't (see error).
    installed: Option<String>,
    /// Why the open model can't be used, if it can't.
    error: Option<String>,
    /// The model picked in the launcher: "claude" or "open".
    kind: assistant::Kind,
    /// What it's called where people see it ("Claude", "Qwen3"), and where it runs.
    name: String,
    #[serde(rename = "where")]
    location: String,
}

/// The server of a server's window.
async fn window_server(window: &tauri::WebviewWindow, state: &AppState) -> CommandResult<Server> {
    state
        .servers
        .lock()
        .await
        .by_label(window.label())
        .ok_or_else(|| "This isn't a server's window.".into())
}

/// Whether the viewer's Claude panel can chat: allowed for this server, and Claude Code installed.
#[tauri::command]
async fn claude_status(
    window: tauri::WebviewWindow,
    state: tauri::State<'_, Arc<AppState>>,
) -> CommandResult<ClaudeStatus> {
    let server = window_server(&window, &state).await?;
    let (settings, open) = {
        let store = state.assistant.lock().await;
        (store.get(), store.open_model().await)
    };
    let (name, location) = settings.label();
    let (installed, error) = match open {
        None => (
            match claude::find() {
                Some(path) => claude::version(&path).await,
                None => None,
            },
            None,
        ),
        Some(Err(e)) => (None, Some(e)),
        Some(Ok(model)) => match open_model::check(&state.http, &model).await {
            Ok(described) => (Some(described), None),
            Err(e) => (None, Some(e)),
        },
    };
    Ok(ClaudeStatus {
        allowed: server.claude,
        installed,
        error,
        kind: settings.kind,
        name,
        location,
    })
}

/// The viewer asks to use Claude Code: the launcher asks the person (a server's page can't allow itself).
#[tauri::command]
async fn claude_request(
    app: AppHandle,
    window: tauri::WebviewWindow,
    state: tauri::State<'_, Arc<AppState>>,
) -> CommandResult<()> {
    let server = window_server(&window, &state).await?;
    if let Ok(mut pending) = state.claude_request.lock() {
        *pending = Some(server.id);
    }
    windows::show_launcher(&app).map_err(|e| e.to_string())?;
    let _ = app.emit_to(windows::LAUNCHER, "pinmeld://claude-request", ());
    Ok(())
}

/// The server waiting for the person to allow Claude, for the launcher to ask about.
#[tauri::command]
async fn take_claude_request(
    state: tauri::State<'_, Arc<AppState>>,
) -> CommandResult<Option<Server>> {
    let id = state.claude_request.lock().ok().and_then(|mut p| p.take());
    let servers = state.servers.lock().await;
    Ok(id.and_then(|id| servers.get(&id)))
}

/// The person allows a server to use Claude Code, or stops it (the launcher). Its window hears so.
#[tauri::command]
async fn set_claude(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    id: String,
    allowed: bool,
) -> CommandResult<()> {
    let mut servers = state.servers.lock().await;
    servers
        .set_claude(&id, allowed)
        .map_err(|e| e.to_string())?;
    if let Some(server) = servers.get(&id) {
        let _ = app.emit_to(server.label().as_str(), "pinmeld://claude-changed", allowed);
    }
    Ok(())
}

/// One turn of the viewer's chat with Claude Code, streamed to `on_progress`. Only for an allowed server, in its own
/// folder of chats.
#[tauri::command]
async fn claude_chat(
    app: AppHandle,
    window: tauri::WebviewWindow,
    state: tauri::State<'_, Arc<AppState>>,
    request: claude::ChatRequest,
    on_progress: tauri::ipc::Channel<claude::Progress>,
) -> CommandResult<claude::ChatReply> {
    let server = window_server(&window, &state).await?;
    if !server.claude {
        return Err("The chat isn't allowed for this server yet.".into());
    }
    let open = state.assistant.lock().await.open_model().await;
    if let Some(model) = open {
        return open_model::chat(&state.http, &model?, request, |progress| {
            let _ = on_progress.send(progress);
        })
        .await;
    }
    let path = claude::find().ok_or("Claude Code isn't installed on this computer.")?;
    let dir = app
        .path()
        .app_data_dir()
        .map_err(|e| e.to_string())?
        .join("claude-chats")
        .join(&server.id);
    let model = std::env::var("PINMELD_CLAUDE_MODEL").unwrap_or_else(|_| "sonnet".into());
    claude::chat(&path, &model, &dir, request, |progress| {
        let _ = on_progress.send(progress);
    })
    .await
}

/// The model the chat uses on this computer, for the launcher.
#[tauri::command]
async fn assistant_settings(
    state: tauri::State<'_, Arc<AppState>>,
) -> CommandResult<assistant::Settings> {
    Ok(state.assistant.lock().await.get())
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct AssistantSet {
    settings: assistant::Settings,
    /// The open model answered ("qwen3:14b at localhost:11434"), or why not: saved either way.
    checked: Result<String, String>,
}

/// The launcher picks the model: Claude Code, or an open model (saved, then checked). Servers' windows hear so.
#[tauri::command]
async fn set_assistant(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    kind: assistant::Kind,
    base_url: Option<String>,
    model: Option<String>,
    api_key: Option<String>,
) -> CommandResult<AssistantSet> {
    let (settings, open) = {
        let mut store = state.assistant.lock().await;
        let settings = store
            .set(
                kind,
                base_url.as_deref(),
                model.as_deref(),
                api_key.as_deref(),
            )
            .await?;
        (settings, store.open_model().await)
    };
    let checked = match open {
        None => claude::find()
            .ok_or_else(|| "Claude Code isn't installed on this computer.".to_owned())
            .map(|p| p.display().to_string()),
        Some(model) => match model {
            Ok(model) => open_model::check(&state.http, &model).await,
            Err(e) => Err(e),
        },
    };
    for server in state.servers.lock().await.list() {
        let _ = app.emit_to(
            server.label().as_str(),
            "pinmeld://claude-changed",
            server.claude,
        );
    }
    Ok(AssistantSet { settings, checked })
}

#[tauri::command]
fn take_pending_link(state: tauri::State<'_, Arc<AppState>>) -> Option<links::Pending> {
    state.pending_link.lock().ok()?.take()
}

/// Opens a `pinmeld://` link (see [links]).
async fn open_link(app: AppHandle, link: String) {
    let Some(page) = links::target(&link) else {
        log::warn!("not a link the app opens: {link}");
        return;
    };
    let state = app.state::<Arc<AppState>>().inner().clone();
    let servers = state.servers.lock().await.list();
    let action = links::action(&page, &servers);
    log::info!("link: {action:?}");
    let result = match action {
        links::Action::Open(server, path) => {
            let _ = state.servers.lock().await.set_last(&server.id);
            windows::open_server(&app, &server, Some(&path))
        }
        links::Action::Browser(address) => app
            .opener()
            .open_url(address, None::<&str>)
            .map_err(Into::into),
        links::Action::Ask(pending) => {
            if let Ok(mut slot) = state.pending_link.lock() {
                *slot = Some(pending.clone());
            }
            let shown = windows::show_launcher(&app);
            // An open launcher hears about it; a new one asks for it when it loads.
            let _ = app.emit_to(windows::LAUNCHER, "pinmeld://pending-link", ());
            shown
        }
    };
    if let Err(e) = result {
        log::error!("{e:#}");
    }
}

/// Opens the server used last, or the launcher.
pub(crate) fn open_start(app: &AppHandle) -> anyhow::Result<()> {
    let state = app.state::<Arc<AppState>>().inner().clone();
    let last = tauri::async_runtime::block_on(async { state.servers.lock().await.last() });
    match last {
        Some(server) => windows::open_server(app, &server, None),
        None => windows::show_launcher(app),
    }
}

pub fn run() {
    env_logger::Builder::from_env(
        env_logger::Env::default().default_filter_or("pinmeld_desktop_lib=info"),
    )
    .init();

    tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, args, _cwd| {
            // Launched again for a link: the deep-link plugin passes it on (to `open_link`).
            if args
                .iter()
                .any(|a| a.starts_with(&format!("{}:", links::SCHEME)))
            {
                return;
            }
            // Launched again (from the menu, a dock, or a desktop's own shortcut for it): bring this one forward.
            windows::bring_forward(app);
        }))
        .plugin(
            tauri_plugin_global_shortcut::Builder::new()
                .with_handler(|app, _shortcut, event| {
                    if event.state() == ShortcutState::Pressed {
                        windows::bring_forward(app);
                    }
                })
                .build(),
        )
        .plugin(tauri_plugin_deep_link::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_updater::Builder::new().build())
        .plugin(tauri_plugin_process::init())
        // Each window opens where and how big it was last time. Not whether it's shown (server windows appear once
        // their page has loaded) or its decorations (set by whether the viewer draws its own title bar).
        .plugin(
            tauri_plugin_window_state::Builder::new()
                .with_state_flags(
                    tauri_plugin_window_state::StateFlags::SIZE
                        | tauri_plugin_window_state::StateFlags::POSITION
                        | tauri_plugin_window_state::StateFlags::MAXIMIZED,
                )
                .build(),
        )
        .register_asynchronous_uri_scheme_protocol(protocol::SCHEME, |ctx, request, responder| {
            protocol::handle(ctx.app_handle(), ctx.webview_label(), request, responder);
        })
        .invoke_handler(tauri::generate_handler![
            list_servers,
            add_server,
            remove_server,
            open_server,
            use_own_title_bar,
            viewer_updated,
            take_pending_link,
            print_html,
            claude_status,
            claude_request,
            take_claude_request,
            set_claude,
            claude_chat,
            assistant_settings,
            set_assistant
        ])
        .setup(|app| {
            let http = reqwest::Client::builder()
                .user_agent(concat!("Pinmeld-Desktop/", env!("CARGO_PKG_VERSION")))
                .redirect(reqwest::redirect::Policy::none())
                .connect_timeout(Duration::from_secs(10))
                .build()?;
            let paths = app.path();
            let state = Arc::new(AppState {
                servers: Mutex::new(ServerStore::load(
                    paths.app_config_dir()?.join("servers.json"),
                )),
                assistant: Mutex::new(assistant::AssistantStore::load(
                    paths.app_config_dir()?.join("assistant.json"),
                )),
                auth: Arc::new(auth::Auth::new(http.clone())),
                cache: Arc::new(cache::AssetCache::new(
                    paths.app_cache_dir()?.join("viewer"),
                    http.clone(),
                )),
                http,
                updated: Default::default(),
                pending_link: Default::default(),
                prints: Default::default(),
                claude_request: Default::default(),
                update: Default::default(),
            });
            app.manage(state);

            // Installers register pinmeld:// links; a build run from elsewhere (an AppImage, `cargo run`) does it here.
            #[cfg(any(target_os = "linux", all(debug_assertions, windows)))]
            if let Err(e) = app.deep_link().register_all() {
                log::warn!("couldn't register pinmeld:// links: {e}");
            }
            let servers = tauri::async_runtime::block_on(async {
                app.state::<Arc<AppState>>().servers.lock().await.list()
            });
            if let Err(e) = tray::create(app.handle(), &servers) {
                log::warn!("no tray icon, so closing the last window quits: {e:#}");
            }
            updates::watch(app.handle().clone());
            // Brings Pinmeld forward from any app. Where the desktop doesn't let apps take keys (Wayland), its own
            // shortcut settings can run the app instead, which does the same.
            if let Err(e) = app.global_shortcut().register(SUMMON) {
                log::warn!("couldn't take {SUMMON}: {e}");
            }
            let handle = app.handle().clone();
            app.deep_link().on_open_url(move |event| {
                for url in event.urls() {
                    tauri::async_runtime::spawn(open_link(handle.clone(), url.to_string()));
                }
            });
            match app.deep_link().get_current().ok().flatten() {
                Some(urls) if !urls.is_empty() => {
                    for url in urls {
                        tauri::async_runtime::spawn(open_link(
                            app.handle().clone(),
                            url.to_string(),
                        ));
                    }
                }
                _ => open_start(app.handle())?,
            }
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building the app")
        .run(|app, event| {
            // Closing the last window leaves the app in the tray (Quit there ends it). Without a tray to come back
            // to, closing it quits.
            if let tauri::RunEvent::ExitRequested {
                code: None, api, ..
            } = &event
                && app.tray_by_id(tray::TRAY).is_some()
            {
                api.prevent_exit();
            }
        });
}

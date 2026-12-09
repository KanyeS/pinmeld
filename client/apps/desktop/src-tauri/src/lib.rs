//! Pinmeld for the desktop: each Pinmeld server's viewer and docs in a window of its own, signed in once, opening at
//! once from a local copy. See the modules for the parts: [servers], [auth], [cache], [protocol], [windows].

mod auth;
mod cache;
mod protocol;
mod servers;
mod windows;

use std::sync::Arc;
use std::time::Duration;
use tauri::{AppHandle, Manager};
use tokio::sync::Mutex;

use servers::{Server, ServerStore};

pub struct AppState {
    pub servers: Mutex<ServerStore>,
    pub auth: Arc<auth::Auth>,
    pub cache: Arc<cache::AssetCache>,
    pub http: reqwest::Client,
    /// Windows whose server has a newer viewer than the one they have open (by label).
    pub updated: std::sync::Mutex<std::collections::HashSet<String>>,
}

type CommandResult<T> = Result<T, String>;

#[tauri::command]
async fn list_servers(state: tauri::State<'_, Arc<AppState>>) -> CommandResult<Vec<Server>> {
    Ok(state.servers.lock().await.list())
}

/// Adds a server once it has checked that the address is a Pinmeld server.
#[tauri::command]
async fn add_server(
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
    state
        .servers
        .lock()
        .await
        .add(Server::new(origin))
        .map_err(|e| e.to_string())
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
    state
        .servers
        .lock()
        .await
        .remove(&id)
        .map_err(|e| e.to_string())
}

#[tauri::command]
async fn open_server(
    app: AppHandle,
    state: tauri::State<'_, Arc<AppState>>,
    id: String,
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
    windows::open_server(&app, &server, None).map_err(|e| e.to_string())?;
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

/// Opens the server used last, or the launcher.
fn open_start(app: &AppHandle) -> anyhow::Result<()> {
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
        .plugin(tauri_plugin_single_instance::init(|app, _args, _cwd| {
            // Launched again: bring this one forward.
            if let Some(window) = app.webview_windows().values().next() {
                let _ = window.unminimize();
                let _ = window.show();
                let _ = window.set_focus();
            } else if let Err(e) = open_start(app) {
                log::error!("{e:#}");
            }
        }))
        .plugin(tauri_plugin_opener::init())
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
            viewer_updated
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
                auth: Arc::new(auth::Auth::new(http.clone())),
                cache: Arc::new(cache::AssetCache::new(
                    paths.app_cache_dir()?.join("viewer"),
                    http.clone(),
                )),
                http,
                updated: Default::default(),
            });
            app.manage(state);
            open_start(app.handle())?;
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building the app")
        .run(|_app, _event| {});
}

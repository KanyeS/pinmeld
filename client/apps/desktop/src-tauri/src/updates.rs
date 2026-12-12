//! Updates of the app itself (the viewer comes from each server; see [crate::cache]). Shortly after starting and then
//! every few hours, the app asks GitHub Releases for a newer version, signed with the project's update key. A newer
//! one is downloaded in the background and offered in the tray ("Restart to update"), never installed unasked: on
//! Windows installing closes the app.
//!
//! Only installs that can replace themselves update this way: macOS, Windows and AppImage. A .deb or .rpm belongs to
//! the system's package manager, so there the tray links to the download instead.

use std::sync::Arc;
use std::time::Duration;
use tauri::{AppHandle, Manager};
use tauri_plugin_updater::{Update, UpdaterExt};

const FIRST_CHECK: Duration = Duration::from_secs(30);
const EVERY: Duration = Duration::from_secs(6 * 60 * 60);
pub const RELEASES: &str = "https://github.com/KanyeS/pinmeld/releases/latest";

/// A newer version, ready to install (or, where the app can't update itself, to download).
pub enum Ready {
    Install(Arc<Update>, Arc<Vec<u8>>),
    Download(String),
}

impl Ready {
    pub fn version(&self) -> &str {
        match self {
            Ready::Install(update, _) => &update.version,
            Ready::Download(version) => version,
        }
    }
}

/// Whether this install can replace itself.
#[cfg(target_os = "linux")]
fn self_updating(app: &AppHandle) -> bool {
    app.env().appimage.is_some()
}

/// Whether this install can replace itself.
#[cfg(not(target_os = "linux"))]
fn self_updating(_app: &AppHandle) -> bool {
    true
}

pub fn watch(app: AppHandle) {
    // Not from a development build: it isn't a release, and would offer to replace itself with one.
    if cfg!(debug_assertions) {
        return;
    }
    tauri::async_runtime::spawn(async move {
        tokio::time::sleep(FIRST_CHECK).await;
        loop {
            if let Err(e) = check(&app).await {
                log::info!("updates: couldn't check: {e:#}");
            }
            tokio::time::sleep(EVERY).await;
        }
    });
}

async fn check(app: &AppHandle) -> anyhow::Result<()> {
    let Some(update) = app.updater()?.check().await? else {
        return Ok(());
    };
    let state = crate::state(app);
    let known = state
        .update
        .lock()
        .ok()
        .and_then(|u| u.as_ref().map(|r| r.version().to_owned()));
    if known.as_deref() == Some(update.version.as_str()) {
        return Ok(());
    }
    log::info!("updates: {} is out", update.version);
    let ready = if self_updating(app) {
        let bytes = update.download(|_, _| {}, || {}).await?;
        Ready::Install(Arc::new(update), Arc::new(bytes))
    } else {
        Ready::Download(update.version.clone())
    };
    if let Ok(mut slot) = state.update.lock() {
        *slot = Some(ready);
    }
    crate::tray::refresh(app, &state.servers.lock().await.list());
    Ok(())
}

/// The tray's "Restart to update" (or "Download").
pub fn apply(app: &AppHandle) {
    let ready = crate::state(app)
        .update
        .lock()
        .ok()
        .and_then(|mut u| u.take());
    match ready {
        Some(Ready::Install(update, bytes)) => match update.install(bytes.as_slice()) {
            Ok(()) => app.restart(),
            Err(e) => log::error!("updates: couldn't install {}: {e:#}", update.version),
        },
        Some(Ready::Download(_)) => {
            use tauri_plugin_opener::OpenerExt;
            let _ = app.opener().open_url(RELEASES, None::<&str>);
        }
        None => {}
    }
}

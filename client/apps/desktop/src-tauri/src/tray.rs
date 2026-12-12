//! The tray icon. Closing the last window leaves the app running here, so opening it again is quick; its menu opens a
//! server, the launcher, or quits for real.

use anyhow::Result;
use std::sync::Arc;
use tauri::menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Manager};

use crate::AppState;
use crate::servers::Server;
use crate::windows;

pub const TRAY: &str = "pinmeld";
const SERVER: &str = "server:";
const LAUNCHER: &str = "launcher";
const QUIT: &str = "quit";
const UPDATE: &str = "update";

pub fn create(app: &AppHandle, servers: &[Server]) -> Result<()> {
    let mut tray = TrayIconBuilder::with_id(TRAY)
        .tooltip("Pinmeld")
        .menu(&menu(app, servers)?)
        // A click brings the app forward (where the platform reports clicks: not on Linux, where it opens the menu).
        .show_menu_on_left_click(false)
        .on_menu_event(on_menu)
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                windows::bring_forward(tray.app_handle());
            }
        });
    if let Some(icon) = app.default_window_icon() {
        tray = tray.icon(icon.clone());
    }
    tray.build(app)?;
    Ok(())
}

/// After servers are added or removed.
pub fn refresh(app: &AppHandle, servers: &[Server]) {
    if let Some(tray) = app.tray_by_id(TRAY)
        && let Ok(menu) = menu(app, servers)
    {
        let _ = tray.set_menu(Some(menu));
    }
}

fn menu(app: &AppHandle, servers: &[Server]) -> Result<Menu<tauri::Wry>> {
    let menu = Menu::new(app)?;
    let update = crate::state(app).update.lock().ok().and_then(|u| {
        u.as_ref().map(|ready| match ready {
            crate::updates::Ready::Install(..) => {
                format!("Restart to update to {}", ready.version())
            }
            crate::updates::Ready::Download(..) => format!("Download Pinmeld {}…", ready.version()),
        })
    });
    if let Some(label) = update {
        menu.append(&MenuItem::with_id(app, UPDATE, label, true, None::<&str>)?)?;
        menu.append(&PredefinedMenuItem::separator(app)?)?;
    }
    for server in servers {
        menu.append(&MenuItem::with_id(
            app,
            format!("{SERVER}{}", server.id),
            &server.name,
            true,
            None::<&str>,
        )?)?;
    }
    if !servers.is_empty() {
        menu.append(&PredefinedMenuItem::separator(app)?)?;
    }
    menu.append(&MenuItem::with_id(
        app,
        LAUNCHER,
        "Servers…",
        true,
        None::<&str>,
    )?)?;
    menu.append(&PredefinedMenuItem::separator(app)?)?;
    menu.append(&MenuItem::with_id(
        app,
        QUIT,
        "Quit Pinmeld",
        true,
        None::<&str>,
    )?)?;
    Ok(menu)
}

fn on_menu(app: &AppHandle, event: MenuEvent) {
    let id = event.id().as_ref();
    if id == QUIT {
        app.exit(0);
    } else if id == UPDATE {
        crate::updates::apply(app);
    } else if id == LAUNCHER {
        if let Err(e) = windows::show_launcher(app) {
            log::error!("{e:#}");
        }
    } else if let Some(server_id) = id.strip_prefix(SERVER) {
        let (app, server_id) = (app.clone(), server_id.to_owned());
        tauri::async_runtime::spawn(async move {
            let state = app.state::<Arc<AppState>>().inner().clone();
            let mut servers = state.servers.lock().await;
            let Some(server) = servers.get(&server_id) else {
                return;
            };
            let _ = servers.set_last(&server.id);
            drop(servers);
            if let Err(e) = windows::open_server(&app, &server, None) {
                log::error!("{e:#}");
            }
        });
    }
}

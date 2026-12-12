fn main() {
    // The launcher's commands each get a permission (allow-<command>), so only windows granted them in capabilities/
    // (the launcher, never a server's window) can call them.
    tauri_build::try_build(tauri_build::Attributes::new().app_manifest(
        tauri_build::AppManifest::new().commands(&[
            "list_servers",
            "add_server",
            "remove_server",
            "open_server",
            "use_own_title_bar",
            "viewer_updated",
            "take_pending_link",
            "print_html",
        ]),
    ))
    .expect("failed to run tauri-build");
}

fn main() {
    // The app's commands each get a permission (allow-<command>), so only windows granted them in capabilities/ can call
    // them: the launcher's (servers, allowing Claude) never a server's window.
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
            "claude_status",
            "claude_request",
            "claude_chat",
            "take_claude_request",
            "set_claude",
            "assistant_settings",
            "set_assistant",
        ]),
    ))
    .expect("failed to run tauri-build");
}

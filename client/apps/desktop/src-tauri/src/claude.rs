//! Claude in the desktop app: the viewer's Claude panel chats with the Claude Code CLI installed on this computer, on
//! the person's own Claude plan, the way the browser extension does through its helper
//! (claude-plugin/improve/pinmeld-claude-host.mjs). The same flags: no tools, no MCP servers, no settings or CLAUDE.md,
//! and a fixed system prompt (chat-system-prompt.txt, the helper's CHAT_SYSTEM_PROMPT; a test keeps them the same).
//!
//! Claude can't change anything: it proposes replies and resolves, and the viewer carries one out only when the person
//! presses its button. Each server gets its own folder for its chats' sessions, so one server's page can never pick up
//! another's conversation; and a server's page can chat only once the person allowed it in the launcher.

use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::time::Duration;
use tokio::io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader};
use tokio::process::Command;

pub const SYSTEM_PROMPT: &str = include_str!("chat-system-prompt.txt");
const PROMPT_FILE: &str = "chat-system-prompt.txt";
/// A turn longer than this is given up on (as the helper does).
const TIMEOUT: Duration = Duration::from_secs(170);
const MAX_MESSAGE: usize = 10_000;
const MAX_CONTEXT: usize = 60_000;

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ChatRequest {
    pub message: String,
    /// What was attached (a thread), as text: only what's new to the conversation.
    #[serde(default)]
    pub context: Option<String>,
    /// Claude Code's session, to continue a conversation.
    #[serde(default)]
    pub session_id: Option<String>,
    /// The turns before this one, oldest first: what an open model is given each time, and what Claude Code starts
    /// from when it can't resume a session (a chat begun with another model).
    #[serde(default)]
    pub history: Vec<Turn>,
}

/// An earlier turn: what the person said (and attached), or the answer.
#[derive(Debug, Clone, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct Turn {
    pub role: Role,
    pub text: String,
    #[serde(default)]
    pub context: Option<String>,
}

#[derive(Debug, Clone, Copy, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
pub enum Role {
    User,
    Assistant,
}

/// The most of a chat's earlier turns passed on, in characters: the newest are kept.
const MAX_HISTORY: usize = 100_000;

/// The newest earlier turns that fit in MAX_HISTORY, without an answer at the start whose question didn't fit (some
/// APIs refuse a conversation the assistant begins).
pub fn history_of(turns: &[Turn]) -> Vec<Turn> {
    let mut kept = Vec::new();
    let mut size = 0;
    for turn in turns.iter().rev() {
        size +=
            turn.text.chars().count() + turn.context.as_deref().map_or(0, |c| c.chars().count());
        if size > MAX_HISTORY {
            break;
        }
        kept.push(turn.clone());
    }
    kept.reverse();
    let first_question = kept
        .iter()
        .position(|t| t.role == Role::User)
        .unwrap_or(kept.len());
    kept.split_off(first_question)
}

/// The first message to Claude Code of a chat that began elsewhere: the earlier turns as a transcript, then this turn
/// (as the helper writes it).
pub fn prompt_with_history(message: &str, context: Option<&str>, history: &[Turn]) -> String {
    if history.is_empty() {
        return prompt(message, context);
    }
    let said: Vec<String> = history
        .iter()
        .map(|t| match t.role {
            Role::User => prompt(&t.text, t.context.as_deref()),
            Role::Assistant => format!("<answer>\n{}\n</answer>", t.text),
        })
        .collect();
    format!(
        "<earlier_conversation>\n{}\n</earlier_conversation>\n{}",
        said.join("\n"),
        prompt(message, context)
    )
}

/// What the viewer hears while Claude answers.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(tag = "type", rename_all = "camelCase")]
pub enum Progress {
    Thinking,
    Delta { text: String },
}

#[derive(Debug, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Usage {
    pub input_tokens: u64,
    pub output_tokens: u64,
    pub cost_usd: Option<f64>,
    pub model: Option<String>,
    pub duration_ms: Option<u64>,
}

#[derive(Debug, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ChatReply {
    pub text: String,
    pub session_id: String,
    pub usage: Option<Usage>,
}

/// Where the claude command is: PINMELD_CLAUDE, then PATH, then where its installers put it (an app started from the
/// desktop often has a short PATH).
pub fn find() -> Option<PathBuf> {
    if let Some(path) = std::env::var_os("PINMELD_CLAUDE") {
        return Some(PathBuf::from(path));
    }
    let names: &[&str] = if cfg!(windows) {
        &["claude.exe", "claude.cmd"]
    } else {
        &["claude"]
    };
    let mut dirs: Vec<PathBuf> = std::env::var_os("PATH")
        .map(|p| std::env::split_paths(&p).collect())
        .unwrap_or_default();
    if let Some(home) = std::env::var_os("HOME").or_else(|| std::env::var_os("USERPROFILE")) {
        let home = PathBuf::from(home);
        for dir in [
            ".local/bin",
            ".claude/local",
            ".npm-global/bin",
            ".bun/bin",
            ".volta/bin",
        ] {
            dirs.push(home.join(dir));
        }
    }
    if let Some(appdata) = std::env::var_os("APPDATA") {
        dirs.push(PathBuf::from(appdata).join("npm"));
    }
    dirs.extend(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"].map(PathBuf::from));
    dirs.iter()
        .flat_map(|dir| names.iter().map(move |name| dir.join(name)))
        .find(|path| path.is_file())
}

/// `claude --version`, if it runs.
pub async fn version(claude: &Path) -> Option<String> {
    let output = tokio::time::timeout(
        Duration::from_secs(15),
        Command::new(claude)
            .arg("--version")
            .stdin(Stdio::null())
            .kill_on_drop(true)
            .output(),
    )
    .await
    .ok()?
    .ok()?;
    let text = String::from_utf8_lossy(&output.stdout).trim().to_owned();
    (output.status.success() && !text.is_empty()).then_some(text)
}

/// Claude Code's session ids are UUIDs: nothing else is passed to --resume.
pub fn is_session_id(id: &str) -> bool {
    let parts: Vec<&str> = id.split('-').collect();
    parts.iter().map(|p| p.len()).eq([8, 4, 4, 4, 12])
        && parts
            .iter()
            .all(|p| p.chars().all(|c| c.is_ascii_hexdigit()))
}

pub fn new_session_id() -> String {
    let mut b: [u8; 16] = rand::random();
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    let hex: String = b.iter().map(|x| format!("{x:02x}")).collect();
    format!(
        "{}-{}-{}-{}-{}",
        &hex[..8],
        &hex[8..12],
        &hex[12..16],
        &hex[16..20],
        &hex[20..]
    )
}

fn cut(text: &str, max: usize) -> &str {
    match text.char_indices().nth(max) {
        Some((at, _)) => &text[..at],
        None => text,
    }
}

/// The turn as the message to Claude: what's attached, if anything, then what the person wrote (as the helper sends it).
pub fn prompt(message: &str, context: Option<&str>) -> String {
    let mut parts = Vec::new();
    if let Some(context) = context.filter(|c| !c.trim().is_empty()) {
        parts.push(format!(
            "<attached>\n{}\n</attached>",
            cut(context, MAX_CONTEXT)
        ));
    }
    parts.push(format!(
        "<message>\n{}\n</message>",
        cut(message, MAX_MESSAGE)
    ));
    parts.join("\n")
}

/// The progress in one line of Claude Code's stream-json output, if any.
pub fn progress_of(line: &str) -> Option<Progress> {
    let event: Value = serde_json::from_str(line).ok()?;
    if event["type"] != "stream_event" || event["event"]["type"] != "content_block_delta" {
        return None;
    }
    let delta = &event["event"]["delta"];
    match delta["type"].as_str()? {
        "thinking_delta" => Some(Progress::Thinking),
        "text_delta" => Some(Progress::Delta {
            text: delta["text"].as_str()?.to_owned(),
        }),
        _ => None,
    }
}

fn usage_of(result: &Value) -> Usage {
    let count = |v: &Value| v.as_u64().unwrap_or(0);
    let (mut input, mut output, mut model, mut most) = (0, 0, None, None);
    if let Some(models) = result["modelUsage"].as_object().filter(|m| !m.is_empty()) {
        for (name, m) in models {
            input += count(&m["inputTokens"])
                + count(&m["cacheCreationInputTokens"])
                + count(&m["cacheReadInputTokens"]);
            let out = count(&m["outputTokens"]);
            output += out;
            if most.is_none_or(|most| out > most) {
                most = Some(out);
                model = Some(m["canonicalModel"].as_str().unwrap_or(name).to_owned());
            }
        }
    } else {
        let u = &result["usage"];
        input = count(&u["input_tokens"])
            + count(&u["cache_creation_input_tokens"])
            + count(&u["cache_read_input_tokens"]);
        output = count(&u["output_tokens"]);
    }
    Usage {
        input_tokens: input,
        output_tokens: output,
        cost_usd: result["total_cost_usd"].as_f64(),
        model,
        duration_ms: result["duration_ms"].as_u64(),
    }
}

/// Claude Code's result line as the reply: its text, the session (the one asked for, if it names none) and what it used.
pub fn reply_of(result: &Value, session_id: &str) -> Result<ChatReply, String> {
    let text = result["result"].as_str().map(str::trim).unwrap_or_default();
    if result["is_error"] == true || result["result"].as_str().is_none() {
        let first = text.lines().next().unwrap_or_default();
        return Err(if first.is_empty() {
            "Claude couldn't answer.".into()
        } else {
            first.chars().take(300).collect()
        });
    }
    if text.is_empty() {
        return Err("Claude gave an empty answer.".into());
    }
    let session = result["session_id"]
        .as_str()
        .filter(|s| is_session_id(s))
        .unwrap_or(session_id);
    Ok(ChatReply {
        text: text.to_owned(),
        session_id: session.to_owned(),
        usage: Some(usage_of(result)),
    })
}

/// One turn of a chat, streamed: `on_progress` hears Claude thinking and the answer's text as it's written. `dir` is the
/// server's own chat folder, where Claude Code keeps the sessions.
pub async fn chat(
    claude: &Path,
    model: &str,
    dir: &Path,
    request: ChatRequest,
    on_progress: impl Fn(Progress),
) -> Result<ChatReply, String> {
    let message = request.message.trim();
    if message.is_empty() {
        return Err("Write a message first.".into());
    }
    let resume = request.session_id.as_deref().filter(|id| is_session_id(id));
    let session_id = resume.map(str::to_owned).unwrap_or_else(new_session_id);
    std::fs::create_dir_all(dir).map_err(|e| format!("Couldn't make the chat folder: {e}"))?;
    std::fs::write(dir.join(PROMPT_FILE), SYSTEM_PROMPT)
        .map_err(|e| format!("Couldn't write the chat's prompt: {e}"))?;

    let prompt_file = dir.join(PROMPT_FILE);
    let mut command = Command::new(claude);
    command
        .args(["-p", "--model", model])
        .args([
            "--output-format",
            "stream-json",
            "--verbose",
            "--include-partial-messages",
        ])
        .args([
            "--tools",
            "",
            "--strict-mcp-config",
            "--setting-sources",
            "",
        ])
        .args(if resume.is_some() {
            ["--resume", &session_id]
        } else {
            ["--session-id", &session_id]
        })
        .arg("--system-prompt-file")
        .arg(&prompt_file)
        .current_dir(dir)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .kill_on_drop(true);
    #[cfg(windows)]
    command.creation_flags(0x0800_0000); // CREATE_NO_WINDOW
    let mut child = command.spawn().map_err(|e| {
        if e.kind() == std::io::ErrorKind::NotFound {
            "Claude Code isn't installed on this computer.".to_owned()
        } else {
            format!("Couldn't start Claude Code: {e}")
        }
    })?;

    let input = if resume.is_some() {
        prompt(message, request.context.as_deref())
    } else {
        prompt_with_history(
            message,
            request.context.as_deref(),
            &history_of(&request.history),
        )
    };
    let mut stdin = child.stdin.take().ok_or("Couldn't talk to Claude Code.")?;
    let stdout = child.stdout.take().ok_or("Couldn't talk to Claude Code.")?;
    let mut stderr = child.stderr.take().ok_or("Couldn't talk to Claude Code.")?;
    let turn = async {
        // A claude that exits without reading its input closes the pipe: not a failure here.
        let _ = stdin.write_all(input.as_bytes()).await;
        drop(stdin);
        let errors = tokio::spawn(async move {
            let mut text = String::new();
            let _ = stderr.read_to_string(&mut text).await;
            text
        });
        let mut lines = BufReader::new(stdout).lines();
        let (mut result, mut thinking) = (None, false);
        while let Ok(Some(line)) = lines.next_line().await {
            match progress_of(&line) {
                Some(Progress::Thinking) if thinking => {}
                Some(progress) => {
                    thinking |= progress == Progress::Thinking;
                    on_progress(progress);
                }
                None => {
                    if let Ok(event) = serde_json::from_str::<Value>(&line)
                        && event["type"] == "result"
                    {
                        result = Some(event);
                    }
                }
            }
        }
        let status = child.wait().await;
        (result, status, errors.await.unwrap_or_default())
    };
    let (result, status, errors) = tokio::time::timeout(TIMEOUT, turn)
        .await
        .map_err(|_| "Claude took too long to answer.".to_owned())?;
    match result {
        Some(result) => reply_of(&result, &session_id),
        None if resume.is_some() && errors.to_lowercase().contains("no conversation found") => {
            Err("This chat can't be continued on this computer. Start a new chat.".into())
        }
        None => {
            let first = errors
                .trim()
                .lines()
                .next()
                .unwrap_or_default()
                .chars()
                .take(300)
                .collect::<String>();
            Err(if first.is_empty() {
                format!(
                    "Claude Code stopped ({}).",
                    status.map(|s| s.to_string()).unwrap_or_default()
                )
            } else {
                first
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sends_what_is_attached_then_the_message() {
        assert_eq!(
            prompt("Why?", Some("<thread id=\"c1\"/>")),
            "<attached>\n<thread id=\"c1\"/>\n</attached>\n<message>\nWhy?\n</message>"
        );
        assert_eq!(prompt("Hi", Some("  ")), "<message>\nHi\n</message>");
    }

    #[test]
    fn picks_up_a_chat_begun_elsewhere_from_its_history() {
        let turn = |role, text: &str, context: Option<&str>| Turn {
            role,
            text: text.into(),
            context: context.map(str::to_owned),
        };
        let history = vec![
            turn(Role::User, "Hi", Some("<page/>")),
            turn(Role::Assistant, "Hello.", None),
        ];
        assert_eq!(
            prompt_with_history("Go on", None, &history),
            "<earlier_conversation>\n<attached>\n<page/>\n</attached>\n<message>\nHi\n</message>\n<answer>\nHello.\n</answer>\n</earlier_conversation>\n<message>\nGo on\n</message>"
        );
        // Too much: the newest that fit, never beginning with an answer.
        let big = "x".repeat(60_000);
        let long = vec![
            turn(Role::User, "first", Some(&big)),
            turn(Role::Assistant, "a", None),
            turn(Role::User, "second", Some(&big[..50_000])),
            turn(Role::Assistant, "b", None),
        ];
        let kept: Vec<String> = history_of(&long).into_iter().map(|t| t.text).collect();
        assert_eq!(kept, vec!["second", "b"]);
    }

    #[test]
    fn reads_progress_from_the_stream() {
        let line = |delta: &str| {
            format!(
                r#"{{"type":"stream_event","event":{{"type":"content_block_delta","delta":{delta}}}}}"#
            )
        };
        assert_eq!(
            progress_of(&line(r#"{"type":"thinking_delta","thinking":""}"#)),
            Some(Progress::Thinking)
        );
        assert_eq!(
            progress_of(&line(r#"{"type":"text_delta","text":"Hel"}"#)),
            Some(Progress::Delta { text: "Hel".into() })
        );
        assert_eq!(progress_of(r#"{"type":"system"}"#), None);
        assert_eq!(progress_of("not json"), None);
    }

    #[test]
    fn takes_the_reply_and_session_from_the_result() {
        let fallback = "0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b";
        let result: Value = serde_json::from_str(
            r#"{"type":"result","is_error":false,"result":" Hello. ","session_id":"11111111-2222-4333-8444-555555555555","usage":{"input_tokens":10,"output_tokens":5}}"#,
        )
        .unwrap();
        let reply = reply_of(&result, fallback).unwrap();
        assert_eq!(reply.text, "Hello.");
        assert_eq!(reply.session_id, "11111111-2222-4333-8444-555555555555");
        assert_eq!(reply.usage.unwrap().output_tokens, 5);
        let failed: Value = serde_json::from_str(
            r#"{"type":"result","is_error":true,"result":"Not logged in\nmore"}"#,
        )
        .unwrap();
        assert_eq!(reply_of(&failed, fallback), Err("Not logged in".into()));
    }

    #[test]
    fn only_passes_session_ids_on() {
        assert!(is_session_id("0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b"));
        assert!(is_session_id(&new_session_id()));
        assert!(!is_session_id("--dangerously-skip-permissions"));
        assert!(!is_session_id("0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8"));
    }

    #[tokio::test]
    async fn chats_with_a_claude_that_streams() {
        if cfg!(windows) {
            return;
        }
        let dir = std::env::temp_dir().join(format!("pinmeld-claude-test-{}", new_session_id()));
        std::fs::create_dir_all(&dir).unwrap();
        let fake = dir.join("claude");
        std::fs::write(
            &fake,
            "#!/bin/sh\ncat > input.txt\nprintf '%s\\n' \"$@\" > args.txt\n\
             echo '{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"Hi\"}}}'\n\
             echo '{\"type\":\"result\",\"is_error\":false,\"result\":\"Hi.\"}'\n",
        )
        .unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            std::fs::set_permissions(&fake, std::fs::Permissions::from_mode(0o755)).unwrap();
        }
        let chats = dir.join("chats");
        let heard = std::sync::Mutex::new(Vec::new());
        let request = ChatRequest {
            message: "Hello".into(),
            context: None,
            session_id: None,
            history: vec![],
        };
        let reply = chat(&fake, "sonnet", &chats, request, |p| {
            heard.lock().unwrap().push(p)
        })
        .await
        .unwrap();
        assert_eq!(reply.text, "Hi.");
        assert!(is_session_id(&reply.session_id));
        assert_eq!(
            *heard.lock().unwrap(),
            vec![Progress::Delta { text: "Hi".into() }]
        );
        let args = std::fs::read_to_string(chats.join("args.txt")).unwrap();
        assert!(
            args.contains("--session-id\n")
                && args.contains("stream-json")
                && args.contains("--strict-mcp-config")
        );
        assert_eq!(
            std::fs::read_to_string(chats.join("input.txt")).unwrap(),
            "<message>\nHello\n</message>"
        );
        std::fs::remove_dir_all(&dir).unwrap();
    }
}

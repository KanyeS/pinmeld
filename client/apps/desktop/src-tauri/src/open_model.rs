//! An open model for the viewer's chat, in place of Claude Code: any server with an OpenAI-compatible chat API (Ollama,
//! LM Studio, llama.cpp, vLLM, LocalAI, Jan...) at the address the person set in the launcher. The same instructions as
//! Claude's, without saying it's Claude, and no tools: it can only answer and propose, as Claude does. An open model
//! keeps no session, so each turn carries the chat's earlier turns (ChatRequest::history), and the reply's session id
//! only says the chat has begun ("open-…", never a Claude Code session's, so Claude Code later starts afresh).
//!
//! The browser extension's helper does the same in JavaScript (claude-plugin/improve/pinmeld-claude-host.mjs).

use crate::claude::{
    ChatReply, ChatRequest, Progress, Role, SYSTEM_PROMPT, Usage, history_of, prompt,
};
use serde_json::{Value, json};
use std::time::{Duration, Instant};

/// A turn longer than this is given up on (as with Claude Code).
const TIMEOUT: Duration = Duration::from_secs(170);
const CHECK_TIMEOUT: Duration = Duration::from_secs(15);

/// The open model's settings, checked: the API's root (before /chat/completions, no trailing slash), the model, a key.
#[derive(Debug, Clone, PartialEq)]
pub struct OpenModel {
    pub base_url: String,
    pub model: String,
    pub api_key: Option<String>,
}

impl OpenModel {
    /// The settings as typed, checked, or what's wrong with them as a sentence.
    pub fn new(base_url: &str, model: &str, api_key: Option<&str>) -> Result<Self, String> {
        let mut url = url::Url::parse(base_url.trim())
            .map_err(|_| "The open model's address isn't a web address. It looks like http://localhost:11434/v1.".to_owned())?;
        if url.scheme() != "http" && url.scheme() != "https" {
            return Err("The open model's address must start with http:// or https://.".into());
        }
        let model = model.trim();
        if model.is_empty() || model.chars().count() > 200 {
            return Err("Name the model to use, such as qwen3:14b.".into());
        }
        url.set_query(None);
        url.set_fragment(None);
        Ok(Self {
            base_url: url.as_str().trim_end_matches('/').to_owned(),
            model: model.to_owned(),
            api_key: api_key
                .map(str::trim)
                .filter(|k| !k.is_empty())
                .map(str::to_owned),
        })
    }

    /// "qwen3:14b at localhost:11434".
    pub fn describe(&self) -> String {
        let host = url::Url::parse(&self.base_url)
            .ok()
            .and_then(|u| {
                u.host_str().map(|h| match u.port() {
                    Some(port) => format!("{h}:{port}"),
                    None => h.to_owned(),
                })
            })
            .unwrap_or_default();
        format!("{} at {host}", self.model)
    }

    fn request(
        &self,
        client: &reqwest::Client,
        method: reqwest::Method,
        path: &str,
    ) -> reqwest::RequestBuilder {
        let builder = client.request(method, format!("{}{path}", self.base_url));
        match &self.api_key {
            Some(key) => builder.bearer_auth(key),
            None => builder,
        }
    }
}

/// What an open model is called where people see it: "qwen3:14b" → "Qwen3" (as @pinmeld/claude's assistantName).
pub fn name_of(model: &str) -> String {
    let last = model
        .split('/')
        .rfind(|p| !p.is_empty())
        .unwrap_or_default();
    let base = last.split(':').next().unwrap_or_default();
    let kept: String = base
        .chars()
        .filter(|c| c.is_ascii_alphanumeric() || matches!(c, '.' | '_' | '+' | '-'))
        .collect();
    let kept: String = kept
        .trim_start_matches(|c: char| !c.is_ascii_alphanumeric())
        .chars()
        .take(40)
        .collect();
    let mut chars = kept.chars();
    match chars.next() {
        Some(first) => first.to_ascii_uppercase().to_string() + chars.as_str(),
        None => "The model".into(),
    }
}

/// The chat's instructions for a model that isn't Claude.
pub fn system_prompt() -> String {
    SYSTEM_PROMPT.replacen(
        "You are Claude, inside Pinmeld",
        "You are the assistant inside Pinmeld",
        1,
    )
}

/// The messages for one turn: the instructions, the earlier turns, then this one.
pub fn messages(request: &ChatRequest) -> Vec<Value> {
    let mut messages = vec![json!({ "role": "system", "content": system_prompt() })];
    for turn in history_of(&request.history) {
        messages.push(match turn.role {
            Role::User => {
                json!({ "role": "user", "content": prompt(&turn.text, turn.context.as_deref()) })
            }
            Role::Assistant => json!({ "role": "assistant", "content": turn.text }),
        });
    }
    messages.push(json!({
        "role": "user",
        "content": prompt(request.message.trim(), request.context.as_deref()),
    }));
    messages
}

/// Follows an answer as it's written: a reasoning model may first think in a <think>…</think> block at the start of
/// its answer, which isn't shown. `push` takes the text so far and returns what's newly shown, and whether it's thinking.
#[derive(Default)]
pub struct ThinkFilter {
    shown: usize,
}

impl ThinkFilter {
    pub fn visible(raw: &str) -> (String, bool) {
        let start = raw.trim_start();
        if let Some(rest) = start.strip_prefix("<think>") {
            match rest.find("</think>") {
                Some(end) => (
                    rest[end + "</think>".len()..].trim_start().to_owned(),
                    false,
                ),
                None => (String::new(), true),
            }
        } else if "<think>".starts_with(start) {
            (String::new(), false)
        } else {
            (raw.to_owned(), false)
        }
    }

    pub fn push(&mut self, raw: &str) -> (String, bool) {
        let (visible, thinking) = Self::visible(raw);
        let added = visible.get(self.shown..).unwrap_or_default().to_owned();
        self.shown = visible.len();
        (added, thinking)
    }
}

/// An OpenAI-style error body's message, or the status.
fn error_of(status: reqwest::StatusCode, body: &str, model: &OpenModel) -> String {
    let parsed: Value = serde_json::from_str(body).unwrap_or(Value::Null);
    let detail = parsed["error"]["message"]
        .as_str()
        .or(parsed["error"].as_str())
        .or(parsed["message"].as_str())
        .unwrap_or(if parsed.is_null() { body } else { "" });
    let first: String = detail
        .trim()
        .lines()
        .next()
        .unwrap_or_default()
        .chars()
        .take(300)
        .collect();
    if !first.is_empty() {
        return first;
    }
    if status == reqwest::StatusCode::NOT_FOUND {
        return format!(
            "{} has no chat API. Check the address: it usually ends in /v1.",
            model.base_url
        );
    }
    format!("The open model's server answered {status}.")
}

fn unreachable(model: &OpenModel, error: &reqwest::Error) -> String {
    if error.is_timeout() {
        "The model took too long to answer.".into()
    } else {
        format!(
            "Couldn't reach the open model at {}. Is it running?",
            model.base_url
        )
    }
}

/// Checks the server answers and has the model; Ok with "model at host".
pub async fn check(client: &reqwest::Client, model: &OpenModel) -> Result<String, String> {
    let response = model
        .request(client, reqwest::Method::GET, "/models")
        .timeout(CHECK_TIMEOUT)
        .send()
        .await
        .map_err(|e| unreachable(model, &e))?;
    let status = response.status();
    if status == reqwest::StatusCode::UNAUTHORIZED || status == reqwest::StatusCode::FORBIDDEN {
        return Err(error_of(
            status,
            &response.text().await.unwrap_or_default(),
            model,
        ));
    }
    if status.is_success()
        && let Ok(body) = response.json::<Value>().await
        && let Some(listed) = body["data"].as_array().filter(|l| !l.is_empty())
    {
        let ids: Vec<&str> = listed.iter().filter_map(|m| m["id"].as_str()).collect();
        let same = |id: &str| {
            id == model.model
                || id == format!("{}:latest", model.model)
                || model.model == format!("{id}:latest")
        };
        if !ids.iter().any(|id| same(id)) {
            let some = ids.iter().take(8).copied().collect::<Vec<_>>().join(", ");
            return Err(format!(
                "{} has no model called {}. It has: {some}{}",
                model.describe().rsplit(" at ").next().unwrap_or_default(),
                model.model,
                if ids.len() > 8 { "…" } else { "" }
            ));
        }
    }
    Ok(model.describe())
}

/// One turn of the chat, streamed: `on_progress` hears the model thinking and the answer's text as it's written.
pub async fn chat(
    client: &reqwest::Client,
    model: &OpenModel,
    request: ChatRequest,
    on_progress: impl Fn(Progress),
) -> Result<ChatReply, String> {
    if request.message.trim().is_empty() {
        return Err("Write a message first.".into());
    }
    let started = Instant::now();
    let body = json!({
        "model": model.model,
        "messages": messages(&request),
        "stream": true,
        "stream_options": { "include_usage": true },
    });
    let turn = async {
        let mut response = model
            .request(client, reqwest::Method::POST, "/chat/completions")
            .json(&body)
            .send()
            .await
            .map_err(|e| unreachable(model, &e))?;
        let status = response.status();
        if !status.is_success() {
            return Err(error_of(
                status,
                &response.text().await.unwrap_or_default(),
                model,
            ));
        }
        let streamed = response
            .headers()
            .get(reqwest::header::CONTENT_TYPE)
            .and_then(|v| v.to_str().ok())
            .is_some_and(|v| v.contains("text/event-stream"));
        let mut answer = Answer::default();
        if streamed {
            let mut pending = String::new();
            while let Some(bytes) = response.chunk().await.map_err(|e| unreachable(model, &e))? {
                pending.push_str(&String::from_utf8_lossy(&bytes));
                while let Some(end) = pending.find('\n') {
                    let line: String = pending.drain(..=end).collect();
                    answer.line(line.trim(), &on_progress)?;
                }
            }
            answer.line(pending.trim(), &on_progress)?;
        } else {
            let whole: Value = response.json().await.map_err(|e| unreachable(model, &e))?;
            answer.take(&whole, &on_progress)?;
        }
        Ok(answer)
    };
    let answer = tokio::time::timeout(TIMEOUT, turn)
        .await
        .map_err(|_| "The model took too long to answer.".to_owned())??;

    let text = ThinkFilter::visible(&answer.raw).0.trim().to_owned();
    if text.is_empty() {
        return Err("The model gave an empty answer.".into());
    }
    let session_id = request
        .session_id
        .filter(|id| {
            id.strip_prefix("open-")
                .is_some_and(crate::claude::is_session_id)
        })
        .unwrap_or_else(|| format!("open-{}", crate::claude::new_session_id()));
    let count = |v: &Value| v.as_u64().unwrap_or(0);
    Ok(ChatReply {
        text,
        session_id,
        usage: Some(Usage {
            input_tokens: count(&answer.usage["prompt_tokens"]),
            output_tokens: count(&answer.usage["completion_tokens"]),
            cost_usd: None,
            model: Some(answer.model.unwrap_or_else(|| model.model.clone())),
            duration_ms: Some(started.elapsed().as_millis() as u64),
        }),
    })
}

/// The answer as it streams in.
#[derive(Default)]
struct Answer {
    raw: String,
    usage: Value,
    model: Option<String>,
    thinking: bool,
    filter: ThinkFilter,
}

impl Answer {
    /// One line of server-sent events.
    fn line(&mut self, line: &str, on_progress: &impl Fn(Progress)) -> Result<(), String> {
        let Some(data) = line.strip_prefix("data:").map(str::trim) else {
            return Ok(());
        };
        if data.is_empty() || data == "[DONE]" {
            return Ok(());
        }
        match serde_json::from_str::<Value>(data) {
            Ok(chunk) => self.take(&chunk, on_progress),
            Err(_) => Ok(()),
        }
    }

    /// One chunk (or a whole answer, from a server that doesn't stream).
    fn take(&mut self, chunk: &Value, on_progress: &impl Fn(Progress)) -> Result<(), String> {
        if let Some(message) = chunk["error"]["message"]
            .as_str()
            .or(chunk["error"].as_str())
        {
            return Err(message
                .lines()
                .next()
                .unwrap_or_default()
                .chars()
                .take(300)
                .collect());
        }
        if let Some(model) = chunk["model"].as_str() {
            self.model = Some(model.to_owned());
        }
        if chunk["usage"].is_object() {
            self.usage = chunk["usage"].clone();
        }
        let choice = &chunk["choices"][0];
        let delta = if choice["delta"].is_object() {
            &choice["delta"]
        } else {
            &choice["message"]
        };
        let reasoning = ["reasoning_content", "reasoning"]
            .iter()
            .any(|k| delta[k].as_str().is_some_and(|r| !r.is_empty()));
        if reasoning && !self.thinking {
            self.thinking = true;
            on_progress(Progress::Thinking);
        }
        if let Some(content) = delta["content"].as_str().filter(|c| !c.is_empty()) {
            self.raw.push_str(content);
            let (added, thinking) = self.filter.push(&self.raw);
            if thinking && !self.thinking {
                self.thinking = true;
                on_progress(Progress::Thinking);
            }
            if !added.is_empty() {
                on_progress(Progress::Delta { text: added });
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::claude::Turn;
    use tokio::io::{AsyncReadExt, AsyncWriteExt};

    #[test]
    fn checks_the_settings() {
        assert!(
            OpenModel::new("ftp://x", "m", None)
                .unwrap_err()
                .contains("http")
        );
        assert!(
            OpenModel::new("localhost", "m", None)
                .unwrap_err()
                .contains("web address")
        );
        assert!(
            OpenModel::new("http://h/v1", " ", None)
                .unwrap_err()
                .contains("Name the model")
        );
        assert_eq!(
            OpenModel::new(" http://h:1/v1/?x#y ", "m", Some(" ")).unwrap(),
            OpenModel {
                base_url: "http://h:1/v1".into(),
                model: "m".into(),
                api_key: None
            }
        );
        assert_eq!(
            OpenModel::new("http://localhost:11434/v1", "qwen3:14b", None)
                .unwrap()
                .describe(),
            "qwen3:14b at localhost:11434"
        );
    }

    #[test]
    fn names_models_as_the_apps_do() {
        assert_eq!(name_of("qwen3:14b"), "Qwen3");
        assert_eq!(
            name_of("meta-llama/Llama-3.3-70B-Instruct"),
            "Llama-3.3-70B-Instruct"
        );
        assert_eq!(name_of("::"), "The model");
    }

    #[test]
    fn hides_thinking_even_while_its_tag_is_written() {
        let mut filter = ThinkFilter::default();
        assert_eq!(filter.push("<thi"), (String::new(), false));
        assert_eq!(filter.push("<think>hmm"), (String::new(), true));
        assert_eq!(
            filter.push("<think>hmm</think>\nAnswer"),
            ("Answer".into(), false)
        );
        assert_eq!(
            ThinkFilter::default().push("Plain"),
            ("Plain".into(), false)
        );
    }

    #[test]
    fn sends_the_earlier_turns() {
        let request = ChatRequest {
            message: "And now?".into(),
            context: None,
            session_id: None,
            history: vec![
                Turn {
                    role: Role::Assistant,
                    text: "orphan".into(),
                    context: None,
                },
                Turn {
                    role: Role::User,
                    text: "Hi".into(),
                    context: Some("<page/>".into()),
                },
                Turn {
                    role: Role::Assistant,
                    text: "Hello.".into(),
                    context: None,
                },
            ],
        };
        let sent = messages(&request);
        assert!(
            sent[0]["content"]
                .as_str()
                .unwrap()
                .starts_with("You are the assistant inside Pinmeld")
        );
        assert_eq!(
            sent[1]["content"],
            "<attached>\n<page/>\n</attached>\n<message>\nHi\n</message>"
        );
        assert_eq!(sent[2], json!({ "role": "assistant", "content": "Hello." }));
        assert_eq!(sent[3]["content"], "<message>\nAnd now?\n</message>");
        assert_eq!(sent.len(), 4);
    }

    /// A one-request model server on a free port, answering with `reply` (a whole HTTP response); returns its address
    /// and what it was sent.
    async fn serve_once(reply: String) -> (String, tokio::task::JoinHandle<String>) {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = format!("http://{}/v1", listener.local_addr().unwrap());
        let handle = tokio::spawn(async move {
            let (mut socket, _) = listener.accept().await.unwrap();
            let mut seen = Vec::new();
            let mut buf = [0u8; 8192];
            // Headers, then the body (Content-Length), then answer.
            loop {
                let n = socket.read(&mut buf).await.unwrap();
                seen.extend_from_slice(&buf[..n]);
                let text = String::from_utf8_lossy(&seen).to_string();
                if let Some(end) = text.find("\r\n\r\n") {
                    let length = text[..end]
                        .lines()
                        .find_map(|l| {
                            l.to_lowercase()
                                .strip_prefix("content-length:")
                                .map(|v| v.trim().parse::<usize>().unwrap_or(0))
                        })
                        .unwrap_or(0);
                    if seen.len() >= end + 4 + length {
                        break;
                    }
                }
                if n == 0 {
                    break;
                }
            }
            socket.write_all(reply.as_bytes()).await.unwrap();
            socket.shutdown().await.unwrap();
            String::from_utf8_lossy(&seen).to_string()
        });
        (address, handle)
    }

    #[tokio::test]
    async fn chats_with_a_model_that_streams() {
        let chunk = |delta: &str| {
            format!("data: {{\"model\":\"qwen3:14b\",\"choices\":[{{\"delta\":{delta}}}]}}\n\n")
        };
        let body = [
            chunk(r#"{"content":"<think>hmm"}"#),
            chunk(r#"{"content":"</think>Hel"}"#),
            chunk(r#"{"content":"lo."}"#),
            "data: {\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":3}}\n\ndata: [DONE]\n\n"
                .into(),
        ]
        .concat();
        let (address, server) = serve_once(format!(
            "HTTP/1.1 200 OK\r\ncontent-type: text/event-stream\r\ncontent-length: {}\r\n\r\n{body}",
            body.len()
        ))
        .await;
        let model = OpenModel::new(&address, "qwen3:14b", Some("k1")).unwrap();
        let heard = std::sync::Mutex::new(Vec::new());
        let request = ChatRequest {
            message: "Hi".into(),
            context: None,
            // A Claude Code session: not kept, so Claude Code later starts afresh from the history.
            session_id: Some("0b8a3f8e-6b7c-4d1e-9f2a-3c4d5e6f7a8b".into()),
            history: vec![],
        };
        let reply = chat(&reqwest::Client::new(), &model, request, |p| {
            heard.lock().unwrap().push(p)
        })
        .await
        .unwrap();
        assert_eq!(reply.text, "Hello.");
        assert!(reply.session_id.starts_with("open-"));
        let usage = reply.usage.unwrap();
        assert_eq!(
            (usage.input_tokens, usage.output_tokens, usage.cost_usd),
            (12, 3, None)
        );
        assert_eq!(
            *heard.lock().unwrap(),
            vec![
                Progress::Thinking,
                Progress::Delta { text: "Hel".into() },
                Progress::Delta { text: "lo.".into() }
            ]
        );
        let sent = server.await.unwrap();
        assert!(sent.starts_with("POST /v1/chat/completions"));
        assert!(sent.to_lowercase().contains("authorization: bearer k1"));
        assert!(sent.contains("\"stream\":true"));
    }

    #[tokio::test]
    async fn passes_on_the_server_error() {
        let body = r#"{"error":{"message":"model \"nope\" not found, try pulling it first"}}"#;
        let (address, _server) = serve_once(format!(
            "HTTP/1.1 404 Not Found\r\ncontent-type: application/json\r\ncontent-length: {}\r\n\r\n{body}",
            body.len()
        ))
        .await;
        let model = OpenModel::new(&address, "nope", None).unwrap();
        let request = ChatRequest {
            message: "Hi".into(),
            context: None,
            session_id: None,
            history: vec![],
        };
        assert_eq!(
            chat(&reqwest::Client::new(), &model, request, |_| ()).await,
            Err("model \"nope\" not found, try pulling it first".into())
        );
    }

    #[tokio::test]
    async fn checks_the_server_has_the_model() {
        let body = r#"{"data":[{"id":"qwen3:latest"},{"id":"gemma3:12b"}]}"#;
        let response = format!(
            "HTTP/1.1 200 OK\r\ncontent-type: application/json\r\ncontent-length: {}\r\n\r\n{body}",
            body.len()
        );
        let (address, _s) = serve_once(response.clone()).await;
        let model = OpenModel::new(&address, "qwen3", None).unwrap();
        assert!(
            check(&reqwest::Client::new(), &model)
                .await
                .unwrap()
                .starts_with("qwen3 at 127.0.0.1:")
        );
        let (address, _s) = serve_once(response).await;
        let model = OpenModel::new(&address, "llama3.3", None).unwrap();
        assert!(
            check(&reqwest::Client::new(), &model)
                .await
                .unwrap_err()
                .ends_with("has no model called llama3.3. It has: qwen3:latest, gemma3:12b")
        );
    }
}

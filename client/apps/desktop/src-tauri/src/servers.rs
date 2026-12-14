//! The Pinmeld servers this install knows about, kept in the app's config folder.

use anyhow::{Context, Result, bail};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::PathBuf;

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct Server {
    /// Stable, derived from the origin: names the server's window, cache and webview data.
    pub id: String,
    /// e.g. https://pinmeld.example.com (no trailing slash).
    pub origin: String,
    /// What the launcher shows: the host, unless renamed.
    pub name: String,
    /// The server's viewer draws the window's title bar itself, so its window has no native one. Set the first time the
    /// viewer says so: an older viewer doesn't, and its window keeps the native bar (otherwise it couldn't be moved).
    #[serde(default)]
    pub own_title_bar: bool,
    /// The person allowed this server's pages to chat with Claude Code on this computer (in the launcher).
    #[serde(default)]
    pub claude: bool,
}

impl Server {
    pub fn new(origin: String) -> Self {
        let name = url::Url::parse(&origin)
            .ok()
            .and_then(|u| u.host_str().map(str::to_owned))
            .unwrap_or_else(|| origin.clone());
        Self {
            id: id_for(&origin),
            origin,
            name,
            own_title_bar: false,
            claude: false,
        }
    }

    /// The label of the server's window.
    pub fn label(&self) -> String {
        format!("server-{}", self.id)
    }
}

/// 16 hex characters of the origin's SHA-256.
pub fn id_for(origin: &str) -> String {
    Sha256::digest(origin.as_bytes())[..8]
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect()
}

/// What someone typed ("pinmeld.example.com", "https://pinmeld.example.com/orgs/…") as an origin.
pub fn normalize_origin(input: &str) -> Result<String> {
    let input = input.trim();
    if input.is_empty() {
        bail!("Enter the server's address.");
    }
    let with_scheme = if input.contains("://") {
        input.to_owned()
    } else {
        format!("https://{input}")
    };
    let url = url::Url::parse(&with_scheme).context("That isn't a web address.")?;
    if !matches!(url.scheme(), "https" | "http") {
        bail!("The address must start with https:// or http://.");
    }
    if url.host_str().is_none() {
        bail!("That isn't a web address.");
    }
    Ok(url.origin().ascii_serialization())
}

#[derive(Default, Serialize, Deserialize)]
struct Stored {
    servers: Vec<Server>,
    last: Option<String>,
}

pub struct ServerStore {
    path: PathBuf,
    stored: Stored,
}

impl ServerStore {
    pub fn load(path: PathBuf) -> Self {
        let stored = std::fs::read(&path)
            .ok()
            .and_then(|b| serde_json::from_slice(&b).ok())
            .unwrap_or_default();
        Self { path, stored }
    }

    fn save(&self) -> Result<()> {
        if let Some(dir) = self.path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let tmp = self.path.with_extension("json.tmp");
        std::fs::write(&tmp, serde_json::to_vec_pretty(&self.stored)?)?;
        std::fs::rename(tmp, &self.path)?;
        Ok(())
    }

    pub fn list(&self) -> Vec<Server> {
        self.stored.servers.clone()
    }

    pub fn get(&self, id: &str) -> Option<Server> {
        self.stored.servers.iter().find(|s| s.id == id).cloned()
    }

    pub fn by_label(&self, label: &str) -> Option<Server> {
        label.strip_prefix("server-").and_then(|id| self.get(id))
    }

    pub fn last(&self) -> Option<Server> {
        self.stored.last.as_deref().and_then(|id| self.get(id))
    }

    pub fn add(&mut self, server: Server) -> Result<Server> {
        if let Some(existing) = self.get(&server.id) {
            return Ok(existing);
        }
        self.stored.servers.push(server.clone());
        self.save()?;
        Ok(server)
    }

    pub fn remove(&mut self, id: &str) -> Result<()> {
        self.stored.servers.retain(|s| s.id != id);
        if self.stored.last.as_deref() == Some(id) {
            self.stored.last = None;
        }
        self.save()
    }

    /// Remembers that the server's viewer draws its own title bar. True if that's new.
    pub fn set_own_title_bar(&mut self, id: &str) -> Result<bool> {
        let Some(server) = self.stored.servers.iter_mut().find(|s| s.id == id) else {
            return Ok(false);
        };
        if server.own_title_bar {
            return Ok(false);
        }
        server.own_title_bar = true;
        self.save()?;
        Ok(true)
    }

    /// Allows a server's pages to chat with Claude Code, or stops them. Only the launcher asks for this.
    pub fn set_claude(&mut self, id: &str, allowed: bool) -> Result<()> {
        let Some(server) = self.stored.servers.iter_mut().find(|s| s.id == id) else {
            bail!("That server isn't in the list any more.");
        };
        server.claude = allowed;
        self.save()
    }

    pub fn set_last(&mut self, id: &str) -> Result<()> {
        if self.stored.last.as_deref() != Some(id) {
            self.stored.last = Some(id.to_owned());
            self.save()?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalizes_what_people_type() {
        assert_eq!(
            normalize_origin("pinmeld.example.com").unwrap(),
            "https://pinmeld.example.com"
        );
        assert_eq!(
            normalize_origin(" https://Pinmeld.Example.com/orgs/1?x=1 ").unwrap(),
            "https://pinmeld.example.com"
        );
        assert_eq!(
            normalize_origin("http://localhost:8080/").unwrap(),
            "http://localhost:8080"
        );
        assert!(normalize_origin("").is_err());
        assert!(normalize_origin("ftp://example.com").is_err());
    }

    #[test]
    fn remembers_servers_and_the_last_one_opened() {
        let dir = std::env::temp_dir().join(format!("pinmeld-servers-{}", std::process::id()));
        let path = dir.join("servers.json");
        let mut store = ServerStore::load(path.clone());
        let a = store.add(Server::new("https://a.example".into())).unwrap();
        store.add(Server::new("https://a.example".into())).unwrap();
        store.set_last(&a.id).unwrap();

        let store = ServerStore::load(path);
        assert_eq!(store.list().len(), 1);
        assert_eq!(store.last().unwrap().name, "a.example");
        assert_eq!(store.by_label(&a.label()).unwrap(), a);
        std::fs::remove_dir_all(dir).ok();
    }
}

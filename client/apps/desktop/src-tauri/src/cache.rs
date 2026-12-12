//! Each server's own build of the viewer, kept on disk so the app opens without waiting for the network and keeps working
//! offline. Files under /assets/ have content hashes in their names and never change, so once fetched they are used for
//! good. Everything else (index.html, favicon…) is served from disk at once and checked with the server in the
//! background by ETag; a newer version is used from the next load, and the window is told it's there. That way the viewer always matches the server it
//! talks to, whatever version a self-hosted server runs.

use anyhow::{Result, bail};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::PathBuf;

use crate::servers::Server;

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Meta {
    pub content_type: String,
    pub etag: Option<String>,
    pub csp: Option<String>,
}

#[derive(Clone, Debug)]
pub struct Cached {
    pub meta: Meta,
    pub body: Vec<u8>,
}

pub struct AssetCache {
    root: PathBuf,
    http: reqwest::Client,
}

pub enum Fetched {
    Fresh(Cached),
    NotModified,
    /// The server answered, but not with the file (e.g. 404): passed on, not kept.
    Status(u16),
}

impl AssetCache {
    pub fn new(root: PathBuf, http: reqwest::Client) -> Self {
        Self { root, http }
    }

    fn paths(&self, server: &Server, path: &str) -> (PathBuf, PathBuf) {
        let key: String = Sha256::digest(path.as_bytes())[..12]
            .iter()
            .map(|b| format!("{b:02x}"))
            .collect();
        let dir = self.root.join(&server.id);
        (
            dir.join(format!("{key}.body")),
            dir.join(format!("{key}.meta.json")),
        )
    }

    pub fn read(&self, server: &Server, path: &str) -> Option<Cached> {
        let (body, meta) = self.paths(server, path);
        let meta: Meta = serde_json::from_slice(&std::fs::read(meta).ok()?).ok()?;
        Some(Cached {
            meta,
            body: std::fs::read(body).ok()?,
        })
    }

    fn write(&self, server: &Server, path: &str, cached: &Cached) -> Result<()> {
        let (body, meta) = self.paths(server, path);
        std::fs::create_dir_all(body.parent().expect("a folder"))?;
        // Body first, then meta: a file is only read once its meta is there.
        let tmp = body.with_extension("tmp");
        std::fs::write(&tmp, &cached.body)?;
        std::fs::rename(tmp, &body)?;
        std::fs::write(meta, serde_json::to_vec(&cached.meta)?)?;
        Ok(())
    }

    /// Asks the server for the file, conditionally if there's an ETag, and keeps a new version.
    pub async fn fetch(&self, server: &Server, path: &str, etag: Option<&str>) -> Result<Fetched> {
        let mut request = self.http.get(format!("{}{path}", server.origin));
        if let Some(etag) = etag {
            request = request.header("If-None-Match", etag);
        }
        let response = request.send().await?;
        let status = response.status();
        if status == reqwest::StatusCode::NOT_MODIFIED {
            return Ok(Fetched::NotModified);
        }
        if !status.is_success() {
            return Ok(Fetched::Status(status.as_u16()));
        }
        let header = |name: &str| {
            response
                .headers()
                .get(name)
                .and_then(|v| v.to_str().ok())
                .map(str::to_owned)
        };
        let meta = Meta {
            content_type: header("content-type")
                .unwrap_or_else(|| "application/octet-stream".into()),
            etag: header("etag"),
            csp: header("content-security-policy"),
        };
        let cached = Cached {
            meta,
            body: response.bytes().await?.to_vec(),
        };
        if let Err(e) = self.write(server, path, &cached) {
            log::warn!("cache: couldn't keep {path}: {e:#}");
        }
        Ok(Fetched::Fresh(cached))
    }

    /// The file from disk if there, otherwise from the server. Unless `immutable`, a file from disk is checked with the
    /// server in the background, and `changed` is called if the server has a different one.
    pub async fn get(
        self: &std::sync::Arc<Self>,
        server: &Server,
        path: &str,
        immutable: bool,
        changed: impl FnOnce() + Send + 'static,
    ) -> Result<Result<Cached, u16>> {
        if let Some(cached) = self.read(server, path) {
            if !immutable {
                let (this, server, path, etag) = (
                    self.clone(),
                    server.clone(),
                    path.to_owned(),
                    cached.meta.etag.clone(),
                );
                let old = Sha256::digest(&cached.body);
                tokio::spawn(async move {
                    match this.fetch(&server, &path, etag.as_deref()).await {
                        // Some servers send no ETag, or a new one for the same file: only a different file counts.
                        Ok(Fetched::Fresh(new)) if Sha256::digest(&new.body) != old => {
                            log::info!("cache: {path} changed on {}", server.origin);
                            changed();
                        }
                        Ok(_) => {}
                        Err(e) => log::debug!("cache: couldn't check {path}: {e:#}"),
                    }
                });
            }
            return Ok(Ok(cached));
        }
        match self.fetch(server, path, None).await? {
            Fetched::Fresh(cached) => Ok(Ok(cached)),
            Fetched::Status(status) => Ok(Err(status)),
            Fetched::NotModified => bail!("304 without an ETag"),
        }
    }

    /// Forgets a server's files (when it's removed).
    pub fn clear(&self, server: &Server) {
        let _ = std::fs::remove_dir_all(self.root.join(&server.id));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keeps_files_per_server_and_path() {
        let root = std::env::temp_dir().join(format!("pinmeld-cache-{}", std::process::id()));
        let cache = AssetCache::new(root.clone(), reqwest::Client::new());
        let a = Server::new("https://a.example".into());
        let b = Server::new("https://b.example".into());
        let file = Cached {
            meta: Meta {
                content_type: "text/javascript".into(),
                etag: Some("\"1\"".into()),
                csp: None,
            },
            body: b"x".to_vec(),
        };
        cache.write(&a, "/assets/App-1.js", &file).unwrap();

        let read = cache.read(&a, "/assets/App-1.js").unwrap();
        assert_eq!(read.body, b"x");
        assert_eq!(read.meta.etag.as_deref(), Some("\"1\""));
        assert!(cache.read(&b, "/assets/App-1.js").is_none());
        assert!(cache.read(&a, "/assets/App-2.js").is_none());

        cache.clear(&a);
        assert!(cache.read(&a, "/assets/App-1.js").is_none());
        std::fs::remove_dir_all(root).ok();
    }
}

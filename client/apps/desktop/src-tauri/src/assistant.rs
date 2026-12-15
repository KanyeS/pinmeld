//! Which model the viewer's chat uses on this computer, for the whole app (the launcher sets it): Claude Code, on the
//! person's own Claude plan ([crate::claude]), or an open model on a server they chose ([crate::open_model]). Kept in
//! the app's config folder beside the servers; an open model's API key, if it needs one, is kept in the keychain.
//! Each server's pages still chat only once the person allowed that server (Server::claude).

use anyhow::Result;
use serde::{Deserialize, Serialize};
use std::path::PathBuf;

use crate::open_model::{self, OpenModel};

/// The keychain entry of the open model's API key (beside the servers' sign-ins, which are keyed by origin).
const KEY_ENTRY: &str = "assistant:open-model";

#[derive(Clone, Copy, Debug, Default, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
pub enum Kind {
    #[default]
    Claude,
    Open,
}

/// The settings as kept, and as the launcher shows them (the key itself never leaves the app: only whether there is one).
#[derive(Clone, Debug, Default, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct Settings {
    #[serde(default)]
    pub kind: Kind,
    /// The open model's server, e.g. http://localhost:11434/v1; kept when Claude is picked, for switching back.
    #[serde(default)]
    pub base_url: String,
    #[serde(default)]
    pub model: String,
    #[serde(default)]
    pub has_key: bool,
}

impl Settings {
    /// What the model is called where people see it, and where it runs.
    pub fn label(&self) -> (String, String) {
        match self.kind {
            Kind::Claude => ("Claude".into(), "Claude Code on this computer".into()),
            Kind::Open => (
                open_model::name_of(&self.model),
                OpenModel::new(&self.base_url, &self.model, None)
                    .map(|m| m.describe())
                    .unwrap_or_else(|_| self.model.clone()),
            ),
        }
    }
}

pub struct AssistantStore {
    path: PathBuf,
    settings: Settings,
}

impl AssistantStore {
    pub fn load(path: PathBuf) -> Self {
        let settings = std::fs::read(&path)
            .ok()
            .and_then(|b| serde_json::from_slice(&b).ok())
            .unwrap_or_default();
        Self { path, settings }
    }

    pub fn get(&self) -> Settings {
        self.settings.clone()
    }

    fn save(&self) -> Result<()> {
        if let Some(dir) = self.path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let tmp = self.path.with_extension("json.tmp");
        std::fs::write(&tmp, serde_json::to_vec_pretty(&self.settings)?)?;
        std::fs::rename(tmp, &self.path)?;
        Ok(())
    }

    /// Picks Claude Code, or an open model (checked first). `api_key`: None keeps the one kept, Some("") forgets it.
    pub async fn set(
        &mut self,
        kind: Kind,
        base_url: Option<&str>,
        model: Option<&str>,
        api_key: Option<&str>,
    ) -> Result<Settings, String> {
        let mut next = self.settings.clone();
        next.kind = kind;
        if let (Some(base_url), Some(model)) = (base_url, model) {
            let checked = OpenModel::new(base_url, model, None)?;
            next.base_url = checked.base_url;
            next.model = checked.model;
        } else if kind == Kind::Open {
            OpenModel::new(&next.base_url, &next.model, None)?;
        }
        match api_key.map(str::trim) {
            Some("") => {
                crate::auth::keychain_delete(KEY_ENTRY).await;
                next.has_key = false;
            }
            Some(key) => {
                crate::auth::keychain_set(KEY_ENTRY, key).await;
                next.has_key = true;
            }
            None => {}
        }
        self.settings = next;
        self.save().map_err(|e| e.to_string())?;
        Ok(self.get())
    }

    /// The open model to chat with, key included, if one is picked.
    pub async fn open_model(&self) -> Option<Result<OpenModel, String>> {
        if self.settings.kind != Kind::Open {
            return None;
        }
        let key = if self.settings.has_key {
            crate::auth::keychain_get(KEY_ENTRY).await
        } else {
            None
        };
        Some(OpenModel::new(
            &self.settings.base_url,
            &self.settings.model,
            key.as_deref(),
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn keeps_the_choice_and_checks_an_open_model() {
        let dir = std::env::temp_dir().join(format!(
            "pinmeld-assistant-{}",
            crate::claude::new_session_id()
        ));
        let path = dir.join("assistant.json");
        let mut store = AssistantStore::load(path.clone());
        assert_eq!(store.get().kind, Kind::Claude);
        assert_eq!(store.get().label().0, "Claude");
        assert!(store.open_model().await.is_none());

        assert!(
            store
                .set(Kind::Open, None, None, None)
                .await
                .unwrap_err()
                .contains("web address")
        );
        let set = store
            .set(
                Kind::Open,
                Some("http://localhost:11434/v1/"),
                Some("qwen3:14b"),
                None,
            )
            .await
            .unwrap();
        assert_eq!(set.base_url, "http://localhost:11434/v1");
        assert_eq!(
            set.label(),
            ("Qwen3".into(), "qwen3:14b at localhost:11434".into())
        );

        // Back to Claude, and again to the open model without retyping it.
        store.set(Kind::Claude, None, None, None).await.unwrap();
        let again = AssistantStore::load(path);
        assert_eq!(again.get().kind, Kind::Claude);
        assert_eq!(again.get().model, "qwen3:14b");
        let mut again = again;
        assert_eq!(
            again.set(Kind::Open, None, None, None).await.unwrap().kind,
            Kind::Open
        );
        assert_eq!(
            again.open_model().await.unwrap().unwrap().model,
            "qwen3:14b"
        );
        let _ = std::fs::remove_dir_all(dir);
    }
}

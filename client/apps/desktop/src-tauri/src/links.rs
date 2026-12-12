//! `pinmeld://open?url=<address>` links: open a page of a Pinmeld server in the app.
//!
//! Any web page or email can hand the app such a link, so a link is never trusted to choose a server. One to a server
//! that has been added opens there, where it would have opened from a click in that server's window (hosted sites, the
//! API and sign-in pages go to the browser instead). One to any other server only shows the launcher with the address
//! filled in, so the person decides whether to add it: a look-alike server could otherwise get itself added and ask them
//! to sign in.

use serde::Serialize;

use crate::servers::Server;
use crate::windows::{Destination, destination};

pub const SCHEME: &str = "pinmeld";
/// Longer than any real link; anything more is refused before parsing.
const MAX_LEN: usize = 4096;

/// The page a link asks for, if it's a well-formed link to a web address the app could open.
pub fn target(link: &str) -> Option<url::Url> {
    if link.len() > MAX_LEN {
        return None;
    }
    let link = url::Url::parse(link).ok()?;
    if link.scheme() != SCHEME
        || link.host_str() != Some("open")
        || !matches!(link.path(), "" | "/")
    {
        return None;
    }
    let mut urls = link.query_pairs().filter(|(k, _)| k == "url");
    let (_, url) = urls.next()?;
    if urls.next().is_some() {
        return None;
    }
    let url = url::Url::parse(&url).ok()?;
    let loopback = matches!(url.host_str(), Some("localhost" | "127.0.0.1" | "[::1]"));
    let web = url.scheme() == "https" || (url.scheme() == "http" && loopback);
    if !web || !url.username().is_empty() || url.password().is_some() {
        return None;
    }
    Some(url)
}

/// What to do with a link's page.
#[derive(Debug, PartialEq, Eq)]
pub enum Action {
    /// Open this path in the server's window.
    Open(Server, String),
    /// Not a page of the viewer: the browser, at this address.
    Browser(String),
    /// A server that hasn't been added: ask.
    Ask(Pending),
}

/// A link to a server the person hasn't added, waiting for them to decide (shown by the launcher).
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct Pending {
    pub origin: String,
    pub path: String,
}

pub fn action(url: &url::Url, servers: &[Server]) -> Action {
    let origin = url.origin().ascii_serialization();
    match servers.iter().find(|s| s.origin == origin) {
        Some(server) => match destination(url, server) {
            Destination::InApp(path) => Action::Open(server.clone(), path),
            Destination::Browser(address) => Action::Browser(address),
            Destination::Stay => Action::Browser(url.to_string()),
        },
        None => Action::Ask(Pending {
            origin,
            path: path_of(url),
        }),
    }
}

/// The path, query and fragment of a page.
pub fn path_of(url: &url::Url) -> String {
    let mut path = url.path().to_owned();
    if let Some(q) = url.query() {
        path.push('?');
        path.push_str(q);
    }
    if let Some(f) = url.fragment() {
        path.push('#');
        path.push_str(f);
    }
    path
}

#[cfg(test)]
mod tests {
    use super::*;

    fn link(url: &str) -> String {
        format!(
            "pinmeld://open?url={}",
            url::form_urlencoded::byte_serialize(url.as_bytes()).collect::<String>()
        )
    }

    #[test]
    fn reads_only_open_links_to_web_pages() {
        let page = target(&link("https://pinmeld.example.com/docs/a?x=1#h")).unwrap();
        assert_eq!(page.as_str(), "https://pinmeld.example.com/docs/a?x=1#h");
        assert!(target(&link("http://localhost:8080/docs")).is_some());

        assert!(
            target(&link("http://pinmeld.example.com/")).is_none(),
            "plain http off this computer"
        );
        assert!(target(&link("javascript:alert(1)")).is_none());
        assert!(target(&link("file:///etc/passwd")).is_none());
        assert!(target(&link("https://me:secret@pinmeld.example.com/")).is_none());
        assert!(target("pinmeld://other?url=https%3A%2F%2Fa.example").is_none());
        assert!(target("pinmeld://open/sub?url=https%3A%2F%2Fa.example").is_none());
        assert!(target("https://open?url=https%3A%2F%2Fa.example").is_none());
        assert!(
            target("pinmeld://open?url=https%3A%2F%2Fa.example&url=https%3A%2F%2Fb.example")
                .is_none()
        );
        assert!(target(&link(&format!("https://a.example/{}", "x".repeat(MAX_LEN)))).is_none());
    }

    #[test]
    fn opens_known_servers_and_asks_about_the_rest() {
        let ours = Server::new("https://pinmeld.example.com".into());
        let servers = [ours.clone()];
        let at = |u: &str| action(&url::Url::parse(u).unwrap(), &servers);

        assert_eq!(
            at("https://pinmeld.example.com/docs/a?x=1#h"),
            Action::Open(ours.clone(), "/docs/a?x=1#h".into())
        );
        // A hosted site on the server is never opened in the app.
        assert_eq!(
            at("https://pinmeld.example.com/sites/s/index.html"),
            Action::Browser("https://pinmeld.example.com/sites/s/index.html".into())
        );
        assert_eq!(
            at("https://evil.example/docs/a"),
            Action::Ask(Pending {
                origin: "https://evil.example".into(),
                path: "/docs/a".into()
            })
        );
        // The same host on another port is another server.
        assert!(matches!(
            at("https://pinmeld.example.com:8443/"),
            Action::Ask(_)
        ));
    }
}

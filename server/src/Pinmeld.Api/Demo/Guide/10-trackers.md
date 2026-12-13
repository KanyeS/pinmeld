# Issue trackers

Turn a comment into an issue in the tracker the developers already use, and keep the two in step.

## Connecting a tracker

Product Admins connect trackers under the product's **Settings** tab, as many as they like:

| Tracker | What it needs |
|---|---|
| **GitHub** | The repository, and a fine-grained token with **Issues: read and write**. GitHub Enterprise works too. |
| **GitLab** | The project's path and a token with the `api` scope. Self-managed GitLab works too. |
| **Codeberg, Forgejo, Gitea** | The repository, and a token with issue read and write. |
| **Jira Cloud** | The site, project key, issue type, and an API token with its account email. |
| **Linear** | The team and a personal API key. |
| **Azure DevOps** | The organisation, project, work item type, and a personal access token. |

Pinmeld checks the credentials before saving them. Tokens are stored encrypted, and only their last four characters are
shown again.

## From comment to issue

- **Create issue** on a comment, in the extension or on the comment's page. The issue gets the comment, its replies, the
  page address, a link back, and the page details (browser, window size, console errors, failed requests). Commenters
  and above can do this.
- **Link existing issue** instead: search the tracker's open issues, or paste an issue's address or number.
- The issue then shows on the comment.

```mermaid
sequenceDiagram
  participant P as Pinmeld
  participant T as Tracker
  P->>T: Create issue (comment, replies, page details)
  T-->>P: Issue #42, shown on the comment
  P->>T: Reply in Pinmeld (if set to)
  T-->>P: Comment on the issue appears in the thread
  P->>T: Resolve the comment: close #42
  loop Every 5 minutes
    P->>T: Anything closed or reopened?
    T-->>P: #42 reopened: reopen the comment
  end
```

## Staying in step

- **Comments both ways:** comments on the issue show in the Pinmeld thread, and replies in Pinmeld can be posted to the
  issue.
- **Closing:** resolving a comment closes its issues (unless the connection says not to). An issue linked to several
  comments closes when the last of them is resolved.
- **From the tracker:** Pinmeld checks every 5 minutes. An issue closed there resolves its comment, and one reopened
  there reopens it.
- **Your own account:** connect your own tracker account under **Settings → Connected accounts**, so what you do from
  Pinmeld shows as you.
- **Pull requests:** on a pull request's page, the extension lists the Pinmeld comments linked to it, each opening where
  it was left.
- **Kanbans and Jira:** a kanban can follow a Jira project, with its statuses mapped to columns (see
  [Kanbans and tasks](07-kanban.md)).

Turn trackers off under **Admin → Features** (see [Administering a server](15-admin.md)).

Back to the [Pinmeld guide](00-pinmeld-guide.md).

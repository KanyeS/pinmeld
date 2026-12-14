using System.Text.Json;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Kanban;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Settings;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using YDotNet.Document.Cells;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.SiteMaps;

namespace Pinmeld.Api.Demo;

/// <summary>
/// Builds the demo organisation and its sample data, and wipes it for the daily reset. Everyone who has signed in is put
/// back in it: instance administrators as Owners, everyone else as a Commenter in the "Demo visitors" team, which has
/// Commenter access to the demo product.
/// </summary>
internal sealed partial class DemoSeeder(
    PinmeldDbContext db, DemoPolicy policy, DocIndexer indexer, KanbanEditor kanbans, DocEditBuffer edits, DemoDocGuard guard,
    IHubContext<DocsHub> docsHub, Features.Media.IMediaStore media, SiteMapSecrets siteMapSecrets, TimeProvider clock, ILogger<DemoSeeder> logger)
{
    /// <summary>The people the sample comments and docs are by. They have no sign-in, so nobody can be them.</summary>
    private static readonly (Guid Id, string Name)[] SampleAuthors =
    [
        (Guid.Parse("0193d000-0000-7000-8000-00000000de10"), "Pinmeld team"),
        (Guid.Parse("0193d000-0000-7000-8000-00000000de11"), "Riley (sample)"),
    ];

    /// <summary>One build or reset at a time: the daily one, a retry, and an administrator's could otherwise meet.</summary>
    private static readonly SemaphoreSlim Building = new(1, 1);

    private static Guid Team => SampleAuthors[0].Id;

    private static Guid Riley => SampleAuthors[1].Id;

    /// <summary>Puts a person who just signed in into the demo organisation, if they aren't in it yet.</summary>
    public static async Task JoinAsync(PinmeldDbContext db, User user, List<OrganizationMember> memberships, DateTime now, CancellationToken ct)
    {
        if (memberships.Exists(m => m.OrganizationId == DemoPolicy.OrganizationId)
            || !await db.Organizations.AnyAsync(o => o.Id == DemoPolicy.OrganizationId, ct))
        {
            return;
        }

        var admin = user.IsSystemAdmin;
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = DemoPolicy.OrganizationId, UserId = user.Id, Role = admin ? Role.Owner : Role.Commenter, JoinedAt = now,
        });
        if (!admin && !await db.TeamMembers.AnyAsync(t => t.TeamId == DemoPolicy.VisitorsTeamId && t.UserId == user.Id, ct))
        {
            db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = user.Id, AddedAt = now });
        }
    }

    /// <summary>
    /// Builds the demo organisation unless it was built, to the end, at <paramref name="since"/> or later. One that's
    /// missing is built; one that's older, or that a failed build left without some of its samples, is wiped and built afresh.
    /// </summary>
    /// <returns>Whether it was built now.</returns>
    public async Task<bool> EnsureAsync(DateTime since, CancellationToken ct)
    {
        await Building.WaitAsync(ct);
        try
        {
            var exists = await db.Organizations.AnyAsync(o => o.Id == DemoPolicy.OrganizationId, ct);
            if (exists && await db.InstanceSettings.AnyAsync(s => s.Key == InstanceSetting.DemoBuilt && s.UpdatedAt >= since, ct))
            {
                return false;
            }

            await (exists ? WipeAndSeedAsync(ct) : SeedAsync(ct));
            return true;
        }
        finally
        {
            Building.Release();
        }
    }

    /// <summary>Wipes the demo organisation (comments, docs, kanbans, boards, files) and builds it afresh.</summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        await Building.WaitAsync(ct);
        try
        {
            await WipeAndSeedAsync(ct);
        }
        finally
        {
            Building.Release();
        }
    }

    private async Task WipeAndSeedAsync(CancellationToken ct)
    {
        await edits.FlushAsync(ct);
        var docIds = await db.Docs.Where(d => d.OrganizationId == DemoPolicy.OrganizationId).Select(d => d.Id).ToListAsync(ct);
        var files = await db.StoredObjects.Where(o => o.OrganizationId == DemoPolicy.OrganizationId).Select(o => o.StorageKey).ToListAsync(ct);

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await ForgetBuiltAsync(ct);
            await db.StoredObjects.Where(o => o.OrganizationId == DemoPolicy.OrganizationId).ExecuteDeleteAsync(ct);
            await db.Organizations.Where(o => o.Id == DemoPolicy.OrganizationId).ExecuteDeleteAsync(ct); // the rest cascades
            await ForgetAsync(ct);
            await tx.CommitAsync(ct);
        }

        db.ChangeTracker.Clear();
        guard.Clear();
        foreach (var key in files)
        {
            try
            {
                await media.DeleteAsync(key, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFileNotDeleted(e, key);
            }
        }

        // Anyone still editing a doc that's gone: tell them, so their editor stops and offers to reload.
        foreach (var docId in docIds)
        {
            await docsHub.Clients.Group(DocsHub.Group(docId)).SendAsync("closed", docId, "The demo was reset. Reload to see today's copy.", ct);
        }

        await SeedAsync(ct);
    }

    /// <summary>
    /// Deletes visitors who haven't been back for a while (now that the demo organisation is gone, nothing of theirs is
    /// left but the account), and audit entries older than the demo keeps them.
    /// </summary>
    private async Task ForgetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var options = policy.Options;
        var sampleIds = SampleAuthors.Select(a => a.Id).ToList();
        var cutoff = now.AddDays(-options.ForgetVisitorsAfterDays);
        var stale = db.Users.Where(u => !u.IsSystemAdmin && !sampleIds.Contains(u.Id) && u.LastSignInAt < cutoff
            && !db.OrganizationMembers.Any(m => m.UserId == u.Id));
        await db.Invitations.Where(i => stale.Any(u => u.Id == i.InvitedByUserId)).ExecuteDeleteAsync(ct);
        var forgotten = await stale.ExecuteDeleteAsync(ct);

        var keepFrom = now.AddDays(-options.KeepAuditDays);
        var pruned = await db.AuditEvents.Where(a => a.OccurredAt < keepFrom).ExecuteDeleteAsync(ct);
        LogForgot(forgotten, pruned);
    }

    /// <summary>Visitors are guests to each other: whatever name or picture an account had before the demo, it goes.</summary>
    private async Task MakeGuestsAsync(CancellationToken ct)
    {
        var sampleIds = SampleAuthors.Select(a => a.Id).ToList();
        foreach (var user in await db.Users.Where(u => !u.IsSystemAdmin && !sampleIds.Contains(u.Id)).ToListAsync(ct))
        {
            var guest = DemoPolicy.GuestName(user.Id);
            if (user.DisplayName != guest || user.PreferredName is not null || user.AvatarUrl is not null)
            {
                user.DisplayName = guest;
                user.PreferredName = null;
                user.AvatarUrl = null;
            }
        }
    }

    private Task<int> ForgetBuiltAsync(CancellationToken ct) =>
        db.InstanceSettings.Where(s => s.Key == InstanceSetting.DemoBuilt).ExecuteDeleteAsync(ct);

    private async Task SeedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await ForgetBuiltAsync(ct);
        var options = policy.Options;
        await MakeGuestsAsync(ct);

        foreach (var (id, name) in SampleAuthors)
        {
            if (!await db.Users.AnyAsync(u => u.Id == id, ct))
            {
                db.Users.Add(new User { Id = id, Email = $"sample-{id:N}@demo.pinmeld.invalid", DisplayName = name, EmailNotifications = false, CreatedAt = now });
            }
        }

        db.Organizations.Add(new Organization { Id = DemoPolicy.OrganizationId, Name = options.OrganizationName, DefaultRole = Role.Commenter, CreatedAt = now });
        db.Projects.Add(new Project { Id = DemoPolicy.ProductId, OrganizationId = DemoPolicy.OrganizationId, Name = options.ProductName, CreatedAt = now });
        db.Teams.Add(new Team { Id = DemoPolicy.VisitorsTeamId, OrganizationId = DemoPolicy.OrganizationId, Name = "Demo visitors" });
        db.AccessGrants.Add(new AccessGrant
        {
            OrganizationId = DemoPolicy.OrganizationId, ResourceType = AccessResourceType.Project, ResourceId = DemoPolicy.ProductId,
            PrincipalType = AccessPrincipalType.Team, PrincipalId = DemoPolicy.VisitorsTeamId, Role = Role.Commenter, CreatedAt = now,
        });
        AddGuideProduct(now);

        var people = await db.Users.Where(u => !u.IsDisabled).Select(u => new { u.Id, u.IsSystemAdmin }).ToListAsync(ct);
        foreach (var person in people)
        {
            var sample = Array.Exists(SampleAuthors, a => a.Id == person.Id);
            var role = person.IsSystemAdmin ? Role.Owner : person.Id == Team ? Role.Admin : Role.Commenter;
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = DemoPolicy.OrganizationId, UserId = person.Id, Role = role, JoinedAt = now });
            if (!person.IsSystemAdmin && !sample)
            {
                db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = person.Id, AddedAt = now });
            }
        }

        db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = Riley, AddedAt = now });
        SeedNotice(now);

        await db.SaveChangesAsync(ct);
        await SeedCommentsAsync(now, ct);
        await SeedDocsAsync(now, ct);

        // Last: everything above is in. If any of it fails, this is missing, and a retry or the next start builds it again.
        var builtAt = clock.GetUtcNow().UtcDateTime;
        db.InstanceSettings.Add(new InstanceSetting { Key = InstanceSetting.DemoBuilt, Value = "true", UpdatedAt = builtAt });
        await db.SaveChangesAsync(ct);
        var next = policy.NextReset(now);
        LogBuilt(people.Count, next);
    }

    private async Task SeedCommentsAsync(DateTime now, CancellationToken ct)
    {
        if (policy.PracticePages.Count == 0 || LivePageUrl.Normalize(policy.PracticePages[0], false, false) is not { } page)
        {
            return;
        }

        var comments = new (Guid Author, string Selector, string Tag, string Text, AnnotationKind Kind, object Geometry, string Color, string Body, (Guid Author, string Body)[] Replies)[]
        {
            (Team, "#try-title", "h1", "Try Pinmeld on this page", AnnotationKind.Pin, new { kind = "Pin", point = new { x = 0.02, y = 0.5 } }, "#7c3aed",
                "👋 Welcome! This is a real comment, stored on the demo server. Click it to open the thread, then reply below.",
                [(Riley, "Hi! Replies show up live for everyone on the page."), (Team, "You can resolve a thread when it's sorted, too.")]),
            (Riley, "#practice-buy", "button", "Add to basket", AnnotationKind.Element, new { kind = "Element" }, "#ef4444",
                "This button doesn't do anything when I click it. Expected the basket count to go up. The recording, screenshot and console error (under Page details) came with this comment.",
                [(Team, "Confirmed on Chrome and Firefox. Looks like the click handler never fires.")]),
            (Riley, "#practice-price", "p", "$129", AnnotationKind.Rect, new { kind = "Rect", from = new { x = -0.05, y = -0.2 }, to = new { x = 1.05, y = 1.2 } }, "#f59e0b",
                "Shouldn't this show the sale price as well? The banner says 25% off.", []),
            (Team, "#practice-copy", "p", "", AnnotationKind.Arrow, new { kind = "Arrow", from = new { x = 1.1, y = -0.6 }, to = new { x = 0.9, y = 0.3 } }, "#2563eb",
                "Typo here: \"recieve\" should be \"receive\". Try pinning your own comment on another typo!", []),
        };

        var at = now.AddMinutes(-comments.Length * 10);
        var created = new List<Annotation>();
        foreach (var c in comments)
        {
            at = at.AddMinutes(5);
            var annotation = new Annotation
            {
                PageUrl = page, ProjectId = DemoPolicy.ProductId, OrganizationId = DemoPolicy.OrganizationId, AuthorUserId = c.Author,
                Kind = c.Kind, Body = c.Body, Color = c.Color, ViewportWidth = 1280, CreatedAt = at, UpdatedAt = at,
                Anchor = JsonSerializer.Serialize(new
                {
                    element = new { path = new[] { c.Selector }, xpath = (string?)null, tag = c.Tag, text = c.Text, box = new { x = 0, y = 0, width = 320, height = 48 } },
                }),
                Geometry = JsonSerializer.Serialize(c.Geometry),
            };
            db.Annotations.Add(annotation);
            created.Add(annotation);
            db.AnnotationRevisions.Add(AnnotationEndpoints.Revision(annotation, AnnotationActions.Created, c.Author, at));
            foreach (var (author, body) in c.Replies)
            {
                at = at.AddMinutes(1);
                db.AnnotationReplies.Add(new AnnotationReply { AnnotationId = annotation.Id, AuthorUserId = author, Body = body, CreatedAt = at, UpdatedAt = at });
            }

            await db.SaveChangesAsync(ct);
            await indexer.IndexCommentAsync(annotation, ct);
        }

        // The basket button and the price: in the order above.
        await AddCapturesAsync(created[1], created[2], ct);
    }

    private async Task SeedDocsAsync(DateTime now, CancellationToken ct)
    {
        var practice = policy.PracticePages.Count > 0 ? policy.PracticePages[0] : "https://pinmeld.online/try/";
        var welcome = AddDoc(null, "", "Welcome to the Pinmeld demo", now, $"""
            # Welcome to the Pinmeld demo 👋

            This is a shared playground: everyone who signs in to the demo sees the same comments, docs and kanbans, so be kind.
            Everything here is wiped and put back **every day at {policy.ResetAt:HH:mm} UTC**.

            ## Things to try

            1. Open the [practice page]({practice}) with the Pinmeld extension and pin a comment on it.
            2. Reply to someone's comment, or resolve it.
            3. Edit this doc: it's live, so open it in two windows and watch both update.
            4. Move a card on the [[Demo roadmap]] kanban.
            5. Link a doc to a comment with `[[` and pick one.
            6. See [[Everything a doc can do]], and the docs laid out on the [[Demo map]] board.
            7. Look round the [[Practice shop site map]]: every page of the practice shop, and what's wrong on each.
            8. See live charts on the [[Shop dashboard]] board and in the [[Weekly shop report]] (sample data).

            How does each feature work? The [[Pinmeld guide]] has a doc for each one.

            ## What the demo doesn't do

            - Comments only go on the practice page, not on other sites.
            - No pictures, screenshots, recordings, freehand drawing or links to other websites. (The sample comment on the
              **Add to basket** button has a recording, a screenshot and the console errors, to show what they look like.)
            - Some words aren't allowed.
            - Each person gets {policy.Options.CommentsPerDay} comments, {policy.Options.RepliesPerDay} replies and {policy.Options.DocsPerDay} new docs a day.

            Want all of it? Pinmeld is open source: run your own server with one container. See [[Run your own Pinmeld]].
            """, icon: "party-popper", color: "#7c3aed");
        AddDoc(null, "", "Run your own Pinmeld", now, """
            # Run your own Pinmeld

            Pinmeld is one container and one SQLite file. On your own server there are no demo limits: screenshots, recordings,
            bug context, issue trackers, share links, hosted sites and Claude (MCP) are all available.

            - Source and install guide: https://github.com/KanyeS/pinmeld
            - Back to [[Welcome to the Pinmeld demo]]
            """, icon: "server", color: "#475569");
        var checkout = AddDoc(DemoPolicy.ProductId, "", "Checkout bugs", now, """
            # Checkout bugs

            Notes from testing the practice page's checkout. Link comments here with `[[` so the doc and the page point at each other.

            - The **Add to basket** button does nothing (see the comment on it).
            - The price doesn't show the sale price.

            #bugs #checkout
            """, icon: "bug", color: "#dc2626");
        var roadmap = AddDoc(DemoPolicy.ProductId, "", "Demo roadmap", now, "## To do\n\n## In progress\n\n## Done\n", DocKinds.Kanban,
            icon: "rocket", color: "#2563eb");
        db.KanbanBoards.Add(new KanbanBoard { DocId = roadmap.Id, OrganizationId = DemoPolicy.OrganizationId, KeyPrefix = "DEMO" });
        AddDoc(null, "", "Everything a doc can do", now, Showcase, icon: "sparkles", color: "#e8a100");
        // The sample tags each get their own look too, so the graph and the sidebar show what styling does.
        foreach (var (tag, icon, color) in new[] { ("bugs", "triangle-alert", "#ea580c"), ("checkout", "shopping-cart", "#16a34a"), ("showcase", "wand-sparkles", "#db2777") })
        {
            db.DocTagStyles.Add(new DocTagStyle { OrganizationId = DemoPolicy.OrganizationId, Tag = tag, Icon = icon, Color = color });
        }

        AddBoard(practice, welcome, checkout, roadmap, now);
        var guide = AddGuideDocs(now);
        await AddShopMapAsync(now, ct);
        AddCharts(now);
        await db.SaveChangesAsync(ct);

        foreach (var doc in await db.Docs.Where(d => d.OrganizationId == DemoPolicy.OrganizationId).ToListAsync(ct))
        {
            await indexer.IndexDocAsync(doc, ct);
        }

        // Docs link to ones indexed after them: link those up now that they all exist.
        await indexer.RelinkAsync(DemoPolicy.OrganizationId, [welcome.PathKey, welcome.TitleKey, .. guide.SelectMany(d => new[] { d.PathKey, d.TitleKey })], ct);
        await db.SaveChangesAsync(ct);

        var tasks = new TaskChange[]
        {
            new("Fix the Add to basket button", "Nothing happens on click. See the comment on the practice page.", "In progress", "bug", "high"),
            new("Show the sale price", "The banner says 25% off but the card shows the full price.", null, "story", "medium"),
            new("Fix the \"recieve\" typo", null, "Done", "task", "low"),
            new("Try dragging this card to another column", "Kanbans are live too: open this in two windows.", null, "task", "lowest"),
        };
        foreach (var task in tasks)
        {
            await kanbans.CreateAsync(roadmap.Id, Team, task, ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo reset: deleted {Visitors} inactive visitors and {AuditEntries} old audit entries")]
    private partial void LogForgot(int visitors, int auditEntries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the demo's file {Key}")]
    private partial void LogFileNotDeleted(Exception exception, string key);

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo organisation built: {People} people, next reset {Next:u}")]
    private partial void LogBuilt(int people, DateTime next);

    /// <summary>A sample of everything the editor's cheat sheet lists (MarkdownGuide), so people can see it rendered.</summary>
    private const string Showcase = """
        # Everything a doc can do

        Docs are markdown, edited live. Switch to **Read** (top right) to see this rendered, or keep it open in two windows
        and edit it in one. The ⓘ button in the toolbar lists all of this too.

        ## Text

        **Bold**, *italic*, ***both***, ~~struck out~~, ==highlighted== and `inline code`.

        ## Checkboxes, lists and callouts

        - [x] Open this doc
        - [ ] Tick this box in the reading view
        - [ ] Add a checkbox of your own

        1. Reproduce
        2. Fix
           - Nested lists: indent two spaces
        3. Retest

        > Works on my machine.

        > [!tip] Callouts
        > Kinds: note, tip, success, question, warning, danger, bug, example, quote, important.

        > [!bug] Add to basket
        > Nothing happens on click. See [[Checkout bugs]].

        ---

        ## Tables and code

        | Page | Status | Owner |
        | --- | --- | --- |
        | Checkout | Open | Riley |
        | Basket | Fixed | Pinmeld team |
        | Practice page | Open | You? |

        ```js
        const total = items.reduce((sum, item) => sum + item.price * item.quantity, 0);
        ```

        ## Diagrams

        ```mermaid
        flowchart LR
          A[Comment on a page] e1@--> B{Can reproduce?}
          B -- Yes --> C[Task on the kanban]
          B -- No --> D[Ask for details]
          C e2@--> E[Fixed]
          e1@{ animate: true }
          e2@{ animation: slow }
        ```

        ```mermaid
        sequenceDiagram
          participant You
          participant Extension
          participant Server
          You->>Extension: Pin a comment
          Extension->>Server: Save it
          Server-->>Extension: Everyone on the page sees it
        ```

        ## Maths

        Inline, like $E = mc^2$, or on its own:

        $$
        \sum_{i=1}^{n} i = \frac{n(n+1)}{2}
        $$

        ## Footnotes and emoji

        Tested on Firefox.[^1] :rocket: :white_check_mark: :warning:

        [^1]: And Chrome, on the practice page.

        ## Logic and data

        A doc can work things out as it's read. Switch to **Edit** to see how these are written, and the cheat sheet's
        **Logic and data** section for more.

        {% for step in ["Pin a comment on the practice page", "Link it to a doc", "Resolve it"] %}
        1. {{ step }}
        {% endfor %}

        The [[Demo roadmap]]'s open tasks, listed live:

        {% for t in where(tasks("Demo roadmap"), "done", false) limit: 5 %}
        - {{ t }}: {{ t.column }}
        {% else %}
        Nothing left to do!
        {% endfor %}

        Charts from data sources are live too: see the [[Weekly shop report]].

        ## Pinmeld's own

        - Link a doc: [[Welcome to the Pinmeld demo]], or with your own text: [[Demo roadmap|the roadmap]].
        - Link a heading: [[Everything a doc can do#Diagrams]].
        - Tags, like #showcase, collect docs in the sidebar.
        - Type `[[` to pick a doc, or `@` to mention someone.

        Embed a board with `![[Demo map]]`: a picture of it that plays step by step, like the diagrams above, with a
        diagram's buttons (pause, full screen, PNG and GIF). Here are the same docs laid out on one:

        ![[Demo map]]
        """;

    /// <summary>
    /// A board showing what boards hold: columns, doc cards (one is the kanban), notes, a link and an animated arrow. Built as the
    /// browser's board would save it (boards/boardModel.ts), as <see cref="BoardEditor"/> writes cards.
    /// </summary>
    private void AddBoard(string practice, Doc welcome, Doc checkout, Doc roadmap, DateTime now)
    {
        const double Gap = 12, Header = 44, ColumnWidth = 300, Inner = ColumnWidth - (2 * Gap);
        var z = 0d;
        Dictionary<string, Input> Card(string type, double x, double y, double w, double h, string? parent = null, Action<Dictionary<string, Input>>? fill = null)
        {
            var card = new Dictionary<string, Input>
            {
                ["type"] = Input.String(type), ["x"] = Input.Double(x), ["y"] = Input.Double(y), ["w"] = Input.Double(w), ["h"] = Input.Double(h),
                ["z"] = Input.Double(++z),
            };
            if (parent is not null)
            {
                card["parent"] = Input.String(parent);
            }

            fill?.Invoke(card);
            return card;
        }

        Action<Dictionary<string, Input>> DocCard(Doc doc) => c => c["docId"] = Input.String(doc.Id.ToString());
        Action<Dictionary<string, Input>> Note(string text, string? color = null) => c =>
        {
            c["text"] = Input.Text(text);
            if (color is not null)
            {
                c["color"] = Input.String(color);
            }
        };

        string[] keys = ["start", "welcome", "how", "checkout", "bugs", "roadmap", "practice", "arrows"];
        var ids = keys.ToDictionary(k => k, _ => Guid.NewGuid().ToString(), StringComparer.Ordinal);
        var cards = new Dictionary<string, Dictionary<string, Input>>(StringComparer.Ordinal)
        {
            ["start"] = Card("column", 40, 40, ColumnWidth, 400, fill: c => c["title"] = Input.String("Start here")),
            ["welcome"] = Card("doc", Gap, Header, Inner, 180, ids["start"], DocCard(welcome)),
            ["how"] = Card("note", Gap, Header + 180 + Gap, Inner, 120, ids["start"],
                Note("Drag cards around, or into a column. Double-click empty space for a note, or drag a doc in from the sidebar.")),
            ["checkout"] = Card("column", 380, 40, ColumnWidth, 440, fill: c => c["title"] = Input.String("Checkout")),
            ["bugs"] = Card("doc", Gap, Header, Inner, 180, ids["checkout"], DocCard(checkout)),
            ["roadmap"] = Card("doc", Gap, Header + 180 + Gap, Inner, 180, ids["checkout"], DocCard(roadmap)),
            ["practice"] = Card("link", 720, 40, 280, 120, fill: c =>
            {
                c["url"] = Input.String(practice);
                c["title"] = Input.String("Practice page");
                c["description"] = Input.String("Pin comments on it with the Pinmeld extension.");
            }),
            ["arrows"] = Card("note", 720, 200, 220, 120, fill: Note("Draw an arrow from a card's edge to another card. Docs that link each other get one by themselves.", "#fbcfe8")),
        };

        var board = AddDoc(DemoPolicy.ProductId, "", "Demo map", now, $"""
            - [[Welcome to the Pinmeld demo]]
            - [[Checkout bugs]]
            - [[Demo roadmap]]

            ## Start here

            ## Checkout

            [Practice page]({practice})

            Drag cards around, or into a column. Double-click empty space for a note, or drag a doc in from the sidebar.

            Draw an arrow from a card's edge to another card. Docs that link each other get one by themselves.

            Where the bugs are found
            """, DocKinds.Board, icon: "map", color: "#0891b2");

        using var ydoc = DocText.Load(null, []);
        var cardsMap = ydoc.Map("cards");
        var arrowsMap = ydoc.Map("arrows");
        byte[] empty;
        using (var read = ydoc.ReadTransaction())
        {
            empty = read.StateVectorV1();
        }

        using (var write = ydoc.WriteTransaction())
        {
            foreach (var (key, fields) in cards)
            {
                cardsMap.Insert(write, ids[key], Input.Map(fields));
            }

            arrowsMap.Insert(write, Guid.NewGuid().ToString(), Input.Map(new Dictionary<string, Input>
            {
                ["from"] = Input.String(ids["practice"]), ["to"] = Input.String(ids["bugs"]), ["label"] = Input.String("Where the bugs are found"),
                ["animation"] = Input.String("fast"),
            }));
            write.Commit();
        }

        using var after = ydoc.ReadTransaction();
        board.State = after.StateDiffV1(empty);
    }

    /// <summary>A doc's Yjs state holding <paramref name="markdown"/>, as the editor would have saved it.</summary>
    internal static byte[] TextState(string markdown)
    {
        using var ydoc = DocText.Load(null, []);
        var text = ydoc.Text("content");
        byte[] empty;
        using (var read = ydoc.ReadTransaction())
        {
            empty = read.StateVectorV1();
        }

        using (var write = ydoc.WriteTransaction())
        {
            text.Insert(write, 0, markdown);
            write.Commit();
        }

        using var after = ydoc.ReadTransaction();
        return after.StateDiffV1(empty);
    }

    /// <summary>
    /// Adds a sample doc. Each has its own icon and colour (from the picker's swatches), so the demo shows them off.
    /// Markdown docs are locked, so visitors read and review them but the team's text stays as written; boards and
    /// kanbans stay open for visitors to try.
    /// </summary>
    private Doc AddDoc(
        Guid? projectId, string folder, string title, DateTime now, string content, string kind = DocKinds.Doc, string? icon = null, string? color = null,
        Guid? id = null)
    {
        var doc = new Doc
        {
            Id = id ?? (SampleDocIds.TryGetValue(title, out var sample) ? sample : Guid.CreateVersion7()), OrganizationId = DemoPolicy.OrganizationId, ProjectId = projectId, Kind = kind, CreatedByUserId = Team, CreatedAt = now,
            UpdatedByUserId = Team, UpdatedAt = now, Content = content, Icon = icon, Color = color,
            IsLocked = kind == DocKinds.Doc,
        };
        if (kind == DocKinds.Kanban)
        {
            doc.State = KanbanDoc.InitialState();
        }
        else if (kind == DocKinds.Doc)
        {
            doc.State = TextState(content); // what the editor opens: Content alone is only for search, tags and links
        }

        doc.Place(folder, title);
        db.Docs.Add(doc);
        db.DocRevisions.Add(DocEndpoints.Revision(doc, DocActions.Created, Team, now));
        return doc;
    }
}

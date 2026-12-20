# Contributing to Pinmeld

## Sign-off (DCO)
Every commit must be signed off under the [Developer Certificate of Origin](https://developercertificate.org/):

```
git commit -s
```

## Dependency licences
Only add dependencies that use permissive licences: MIT, Apache-2.0, BSD-2/3-Clause, ISC, 0BSD or PostgreSQL.
GPL/AGPL/LGPL, SSPL, BSL and other "source-available" or commercial licences are not accepted.
Build-only exception for npm packages: `lightningcss` (MPL-2.0, Vite's CSS minifier) runs only at build time and is never included in the extension. The extension bundle must contain only our own code plus permissively licensed runtime dependencies.
`fetch-cookie` (Unlicense) is a Node-only dependency of `@microsoft/signalr`: SignalR only `require`s it when running under Node, so it is never bundled into the extension, and the licence check skips it.
The server edits docs with YDotNet (MIT), bindings to Yjs's Rust core (yrs). `YDotNet.Native.Linux` adds a native library (`libyrs.so`, glibc x64 and arm64) to the published app; it needs only libc and libgcc_s, both in the chiseled .NET image. Docs are Yjs documents, so this is what lets the MCP tools edit them alongside people in the browser.
The server checks docs' mermaid diagrams with ClearScript (MIT), Microsoft's .NET bindings to V8 (BSD-3-Clause). `Microsoft.ClearScript.V8.Native.linux-x64`/`-arm64` add a native V8 library (about 57 MB, glibc x64 and arm64; it needs only libc, libm, libdl, librt and libpthread). Its packages give their licence as a file rather than an SPDX id, so `.github/licenses/nuget-overrides.json` lists them as MIT. That file (`License.txt`, the same in every ClearScript package) is ClearScript's MIT licence followed by the notices of what's built into V8: BSD-style (V8, FDLIBM, Strongtalk, Inspector Protocol, ProtoBuf, Wasm C API, SipHash), MIT (JsonCpp, DFA UTF-8 decoder), zlib, the Unicode licence (ICU), and **LGPL-2.1 for parts of the GNU C Library**, which is the one notice that isn't permissive. Keep ClearScript at a version whose notices have been read like this.
`argparse` (PSF-2.0) is used only by `markdown-it`'s command-line tool, never by the library the viewer bundles, so the licence check skips it too.
The licence check, `pnpm run licenses` in `client/` ([scripts/check-licenses.mjs](client/scripts/check-licenses.mjs); plain `pnpm licenses` is pnpm's own command), reads pnpm's report for every installed package. A package whose `package.json` has no licence field is listed in the script once its licence file has been read.
Viewer runtime exceptions, for mermaid diagrams in docs:
- `elkjs` (offered as EPL-2.0 or GPL-3.0-or-later; we use it under EPL-2.0) is mermaid 12's layout engine. EPL-2.0 is weak copyleft: it covers only elkjs's own files, so our code stays Apache-2.0. It must stay unmodified (changes to it would have to be published under EPL-2.0), and its licence and source location ship with the viewer as `/third-party-notices.txt` (written by `apps/viewer/vite.config.ts`). Note EPL-2.0's section 4: anyone distributing Pinmeld as part of a commercial offering takes on an indemnity towards elkjs's contributors.
- `robust-predicates` (Unlicense, a public-domain dedication like CC0) comes with d3, which mermaid uses.
The client licence check allows `EPL-2.0` and `Unlicense` for these; don't add other packages under them without the same review.

Known traps: SingleFile, MinIO, Duende IdentityServer, MediatR/AutoMapper (newer versions), MassTransit v9+, FluentAssertions v8+, ImageSharp, Redis 7.4+ (use Valkey).

## npm dependencies and supply chain
The client uses pnpm, at the version in `client/package.json` (`engines.pnpm`). Its settings in [client/pnpm-workspace.yaml](client/pnpm-workspace.yaml) are there to keep a hijacked package release out:
- **Nothing younger than 3 days installs** (`minimumReleaseAge`), transitive dependencies included. If an urgent fix is newer, add its exact `name@version` to `minimumReleaseAgeExclude`; pnpm removes the entry once it has aged.
- **Dependencies' install scripts never run** unless the package is listed in `allowBuilds`; an install fails when a new one asks. Allow one only after reading what its script does.
- **Releases that lose their publishing provenance are refused** (`trustPolicy: no-downgrade`).

## Client code (TypeScript)
- **Lint and format with Biome** (`client/biome.json`): `pnpm lint` checks, `pnpm format` fixes. CI fails on any finding. A rule may be suppressed only with `// biome-ignore <rule>: <why>` on the line, saying why it's right there.
- **Architecture tests** (`client/test/architecture.test.ts`) read the source and enforce the layout: no file over 800 lines; no stylesheets in TypeScript strings (shadow-DOM styles live in `.css` files imported with `?inline`); no dead CSS in the panel's and docs' stylesheets; apps don't import each other's source (share code through `packages/`); content scripts render with Preact (its `h()`, no JSX), never React or `preact/compat`, and the overlay package uses no UI library; the extension's page requests match what the background handles. If one fails, fix the structure rather than the test.
- **Parts stay apart**, so one can be changed without the others (`client/test/layers.test.ts`, and `FeatureBoundaryTests` on the server):
  - No cycles between the server's features, or between the folders of the viewer's or the extension's `src/`.
  - `lib/` imports nothing from the rest of its app.
  - An `*Endpoints` class is for HTTP. What another feature or the AI tools need too goes in a service that both call, and new endpoints leave `PinmeldDbContext` to services.
  - A file past 600 lines is worth a look: does it still do one job?

  The first two have no exceptions, and no endpoints class may be used as a service. What's still listed is in `KnownViolations.cs` (endpoints that use the database themselves) and `known-violations.ts` (two long client files). Those lists only get shorter: when you fix one, the test tells you which line to take off. The server's `LongFiles` is empty; a file that really is one job may go on it, with the reason.
- **Pure logic goes in its own module with a unit test.** A module whose doc comment says it's unit-tested must have a test that imports it (checked by the architecture tests).
- **API types are generated, not written.** `@pinmeld/api` holds a copy of the server's OpenAPI document (`openapi.json`), the types generated from it (`src/schema.d.ts`) and a typed fetch client; the viewer and the extension call the server only through it. After changing an endpoint or a request/response record on the server, run the server tests with `PINMELD_UPDATE_OPENAPI=1` to rewrite `openapi.json`, then `pnpm api:generate` in `client/`. CI fails if either file is out of date. On the server, give every endpoint that returns JSON a `.Produces<T>()`, and mark string fields with a fixed set of values `[property: AllowedValues(...)]` so the client gets a union type.
- **Shared code:** DOM helpers (`h`, `lineIcon`, `copyText`, `shadowTokens`, `followColorScheme`) are in `@pinmeld/overlay`; the docs core (Markdown, editor, formatting) is in `@pinmeld/docs`; theme and components in `@pinmeld/ui`.

## Testing
For each change:
1. **Say what must always be true**, and who must *not* be able to do it, before writing the code. "A commenter can't edit" and "another organisation can't tell it exists" are tests too.
2. **For a bug, write the failing test first**, and see it fail.
3. **Use the cheapest test that would catch the mistake:**

   | What could go wrong | Test |
   | --- | --- |
   | The wrong type, a missed case, swapped ids | None: have the compiler refuse it (see below) |
   | Logic on its own: parsing, ordering, merging | Unit test. For "whatever people put in", a property test with `fast-check` (`*.property.test.ts`) |
   | An endpoint, who may call it, the database | Server test over HTTP (`server/tests`) |
   | A rule for the whole codebase | Architecture test: few of them, and their message says how to fix it |
   | Every part working together | Browser test ([apps/viewer/e2e](client/apps/viewer/e2e/README.md)): only for the few paths people can't do without |

4. **Open a pull request to `dev`** and merge it when CI is green.
5. **Try interface changes by hand** before they go to `main`, which releases them.

What the server's tests hold new code to:
- **Every endpoint says who can call it**: `RequireAuthorization()`, or `AllowAnonymous()` and a line with the reason in `EndpointAuthorizationTests`. One that says nothing needs sign-in.
- **Every endpoint that takes an id is called as someone from another organisation** (`CrossOrganizationTests`), with a request made up from the OpenAPI document. If a new one can't be called that way, teach the test how.
- **Queries follow the rules in [Queries](#queries)**: `QueryCountTests` and `TableScanTests` check what they can.
- **Every MCP tool** has a description and says whether it only reads, deletes, or reaches outside Pinmeld.

Coverage (`pnpm test:coverage`, and the Coverage job's summary in CI) shows code that no test runs. It isn't a target. Whether the tests would *notice* a mistake is what mutation testing shows: it breaks the code in small ways and lists the changes no test caught. Run it after changing who can do what, from `server/tests/Pinmeld.Tests`:

```
dotnet tool restore
dotnet stryker                                      # the permission rules, under a minute
dotnet stryker --config-file stryker-access.json    # the server's access checks (about 15 minutes)
```

## Queries
EF Core writes the SQL, so it's easy not to notice what a line of C# asks of the database. In a small test everything is fast.
- **Don't query inside a loop.** Collect the ids and get them all in one query before it: `Where(x => ids.Contains(x.Id))`. `QueryCountTests` calls every `GET` in the API for a small organisation and again for a bigger one, and fails if a query runs more often. For anything else (a `POST`, a hub, background work), add a test like the folder one.
- **Select only the columns you need**, with `.Select(…)`. A doc's text and editing state can be a few MB, and a screenshot more. Use `AsNoTracking()` when you load whole rows that you won't change.
- **Limit every list that can grow**: `OrderBy(…).Take(…)`, and say in the answer when there's more. Always order before `Take` or `First`, or which rows you get is down to chance.
- **Filter in the database**, before `ToListAsync()`, and for what the caller can see too when you can.
- **Give it an index to look in.** `TableScanTests` asks SQLite how it would run every query the tests run, and fails if one reads a whole table. Add an index, or list the query in `KnownScans.cs` with why it needs every row. It looks at the other tests' queries, so run the whole suite.
- **A new index can make other queries slower**, by drawing SQLite away from a better one. One by organisation on a big table usually does, so first try going through what already has an index (a comment's product, a page's run).
- **Don't `Include` two lists in one query**: you get every row of one for every row of the other. Add `AsSplitQuery()`. EF Core's warnings about this, and about `First()` with no order or filter, are errors in tests and development.

On a real server, queries that take over 100 ms are in the log: see [Slow queries](docs/monitoring.md#slow-queries).

## Letting the compiler check
- **Data from outside is `unknown` until it's checked** (responses, files, localStorage, messages from pages): read it with `@pinmeld/json`, never `JSON.parse(...) as X`. An architecture test refuses the cast.
- **Handle every case.** In TypeScript, end a `switch` over a union with `default: value satisfies never`, unless its return type already forces every case. In C#, name every value of our own enums and leave out `_ =>`, so that adding a value is a build error wherever it matters.
- **Access checks take typed ids**: `access.CheckDocAsync(docId.AsDoc(), …)`. Convert a `Guid` where you know what it is (the route parameter), not further in.
- **A missing field and an `undefined` one differ** (`exactOptionalPropertyTypes`). If both are fine in a type of ours, write `field?: T | undefined`; for another library's object, leave the key out (`defined()` in `@pinmeld/json`).
- **Avoid new `!` assertions and `any`**: they tell the compiler to stop checking.

## Commits
Make one focused commit per feature, and keep the build and tests passing on every commit.

## Releases
A push to `main` that passes CI is released by itself: [auto-release.yml](.github/workflows/auto-release.yml) tags it with the next patch version and starts the server image, extension and desktop builds. To change that, put a line of its own in a commit message:
- `Release: minor` or `Release: major`: a bigger version step.
- `Release: skip`, in the latest commit: no release for this push. Its changes go out with the next one.

Pushes that only change docs, workflows or the website aren't released. Pushing a `vX.Y.Z` tag by hand still works.

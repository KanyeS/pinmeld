# Browser tests

The built viewer on the real server, with a fresh database and a stand-in sign-in provider, in headless Chromium. They
cover the few paths that need every part working together; anything a unit or server test can catch belongs there.

From `client/`:

```sh
dotnet build ../server -c Release
pnpm --filter @pinmeld/viewer build:e2e
pnpm --filter @pinmeld/viewer exec playwright-core install chromium-headless-shell
pnpm --filter @pinmeld/viewer e2e
```

`PINMELD_E2E_DOTNET` names another `dotnet` to run the server with, such as a script that runs it in a container.
Screenshots of failures go to `e2e-work/screens`.

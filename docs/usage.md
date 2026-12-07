# Using Local API Proxy

Open **Local API Proxy** from the Start menu after running `LocalApiProxy.Desktop-win-Setup.exe`, or run `dotnet run --project src/LocalApiProxy.App` from the repository. Use **Add proxy** to save an upstream URL, then start it and copy its local endpoint. Edit a running proxy to change settings; saving asks before restarting it. The app provides start/stop all, recent request metadata, database backup, and a Local HTTPS tab. Closing the window drains and stops all listeners.

The commands below are an alternative command-line workflow, run from the repository root. In an installed copy, replace `dotnet run --project src/LocalApiProxy.Cli --` with `%LocalAppData%\LocalApiProxy.Desktop\current\LocalApiProxy.Cli.exe`.

## Profiles and listeners

Create an HTTPS profile:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- profiles add Loans https://loan-api-dev.kandat.io
```

For a strict fixed port, add `--port 12490`. Without it, the engine tries the profile's previous port and then binds an available high port. A fixed port never silently changes.

For explicitly unencrypted localhost access:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- profiles add LoansHttp https://loan-api-dev.kandat.io --http
```

The `--http` flag changes only the local listener. An HTTPS upstream still has normal certificate validation.

List or delete profiles:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- profiles list
dotnet run --project src/LocalApiProxy.Cli -- profiles delete <profile-id>
```

Start one or more saved profiles, or all of them:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- run <profile-id>
dotnet run --project src/LocalApiProxy.Cli -- run <first-id> <second-id>
dotnet run --project src/LocalApiProxy.Cli -- run --all
```

Adding a profile with `--autostart` makes it eligible for `run` with no IDs. This flag does not register the app to launch with Windows. Profiles stay stopped until a host starts them.

Wait for `Running` and copy the displayed endpoint. The application does not probe the upstream on startup, so a running listener does not guarantee the upstream is reachable. Upstream 401, 403, 404, and 500 responses remain ordinary API responses. DNS, connection, and TLS failures normally produce 502; forwarding inactivity timeouts normally produce 504.

One host owns a database at a time. Stop the running host before changing profiles or certificates through another CLI process. The desktop app edits settings and manages listeners within its own process.

## Local HTTPS certificates

```powershell
dotnet run --project src/LocalApiProxy.Cli -- certificate status
dotnet run --project src/LocalApiProxy.Cli -- certificate create
dotnet run --project src/LocalApiProxy.Cli -- certificate trust <thumbprint>
```

Creation stores an app-owned localhost certificate and a non-exportable named key for the current Windows user. It does not establish trust. The trust command checks the selected certificate thumbprint before changing the current-user trust store. Trust can be declined or blocked by organizational policy. An untrusted or expired certificate prevents an HTTPS listener from being reported ready.

Certificates cover `localhost`, `127.0.0.1`, and `::1` and can be reused across local ports. Re-running `create` reuses a healthy certificate or renews one within 30 days of expiry. A replacement requires explicit trust again. Previous certificates are retained for deliberate cleanup.

Export the public certificate for a client with its own trust store:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- certificate export <thumbprint> localhost-public.pem
```

The file must not already exist. No private key is exported. Import it through the client's certificate-trust configuration rather than disabling verification.

Remove an app-owned certificate by exact thumbprint:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- certificate remove <thumbprint>
```

This targets the matching app certificate in the current user's stores and its app-named key. It does not remove unrelated localhost certificates. Keep old thumbprints if you plan to remove certificates after renewal.

## Storage and backup

Default database: `%LocalAppData%\LocalApiProxy\local-api-proxy.db`.

Every command accepts `--database <path>` to use a separate data file. Profiles, allowed origins, and application certificate references are stored through EF Core migrations. Live connections, listener state, and the bounded metadata history remain in memory. Request bodies, tokens, cookies, and private keys are not stored in the database.

Create a consistent backup at a new path:

```powershell
dotnet run --project src/LocalApiProxy.Cli -- database backup C:\Backups\local-api-proxy.db
```

The parent directory must exist. The command refuses to overwrite an existing backup. Database upgrades also create adjacent `.backup-*` files before changing an existing schema. Preserve these until the upgrade is verified; cleanup is currently manual.

## Forwarding behavior and limits

An upstream base such as `https://api.example.com/v1` mounts local `/loans` at upstream `/v1/loans`. Credentials, query strings, and fragments are rejected in configured base URLs; put API query parameters on individual requests.

The engine streams bodies and supports SSE and WebSockets. Default connection timeout is 10 seconds, inactivity timeout 120 seconds, body limit 100 MiB, and shutdown drain five seconds. Change limits in **Edit → Timeouts and forwarding**. Inactivity is different from total stream duration.

Request destinations are fixed by the selected profile. Unexpected Host values, unapproved browser origins, `CONNECT`, absolute-form request targets, and paths escaping the upstream mount are rejected. Incoming forwarded headers are stripped unless generated forwarding headers are explicitly enabled in the profile. No automatic upstream retries or redirect following occur. The upstream system/forward proxy is not used.

Cookies pass through without an app cookie jar or automatic domain rewriting. Browser cookie login and OAuth redirects may require additional configuration. Localhost ports do not isolate browser cookies from one another. Use separate client cookie jars/browser profiles for cookie testing.

In **Edit → Browser access (CORS)**, enable local handling and add exact allowed origins, one per line, such as `http://localhost:5173`. Configure comma-separated allowed methods, allowed request headers, and exposed response headers. Enable credentials only when the frontend needs cookies or HTTP authentication. Local policy replaces upstream CORS headers and answers valid preflights without forwarding them; denied origins/methods/preflights do not reach the upstream. The `Vary` header preserves existing cache variation and adds Origin/preflight fields where needed.

Native HTTP clients such as curl do not require CORS. CLI `--origin` records an approved caller but keeps the upstream CORS behavior until local handling is enabled through the desktop editor. Wildcard and null origins are rejected. A browser may also request local-network permission; this app does not bypass that permission. Credentials do not override SameSite rules or third-party-cookie blocking. For example, a frontend on `127.0.0.1` and a proxy on `localhost` can be considered different sites; align the hostnames or configure the application's cookie flow appropriately.

**Keep upstream redirects local** rewrites only redirects within the configured upstream origin and mount prefix, including relative Location values. External login redirects remain external. **Send generated X-Forwarded headers** replaces caller-supplied forwarded values with generated ones. Both controls are in the profile editor.

The visual request history shows the latest 200 completed events from a bounded 1,000-event buffer per session. Paths/query values, bodies, credentials, and raw exception details are excluded. Upstream status codes remain visible alongside transport error categories. Counts reflect the retained recent buffer, not lifetime totals.

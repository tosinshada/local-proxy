# Troubleshooting

## Port or instance unavailable

A fixed-port listener fails when either localhost address family cannot bind the requested port. Stop the conflicting application, choose another fixed port, or create an Automatic profile. Automatic mode tries the actual listener rather than probing and releasing a temporary socket.

Only one CLI host can hold a given database's `.instance.lock` file. Stop its running proxy process before issuing another command. The lock file may remain on disk after exit; an inactive file is harmless because ownership depends on the open file handle. Do not delete the file while a process owns it.

## Local HTTPS is missing, expired, or untrusted

Run `certificate status`, then `certificate create` if needed. Trust is explicit: `certificate trust <thumbprint>`. If Windows policy blocks it, use an approved client-specific trust setup or deliberately create an HTTP profile. Do not bypass upstream certificate validation.

Some clients use a trust store separate from Windows. Export the public certificate with `certificate export <thumbprint> <new-path>` and configure that client to trust it. No private key is needed by clients. Restart clients that cache certificate trust.

Tests use temporary named keys because Windows Schannel cannot serve TLS using the same ephemeral-key setup as every other platform. The production certificate repository persists app-owned keys for this reason. Automated tests do not install Windows trust; actual user trust prompts and enterprise restrictions require manual validation on the target machine.

## Upstream errors

An upstream 401/403 is not a local certificate failure: supply the API's expected authorization. A 404 may be a valid upstream result; check the configured base path and requested path. Server-generated error bodies/statuses pass through.

Connection, DNS, and outbound TLS failures produce local transport errors while the listener stays running. The engine's in-memory history records forwarding error categories without raw exception messages. The CLI deliberately omits sensitive transport details. Confirm the destination is reachable with an independently authorized client and check whether your network requires a corporate forward proxy, which this version does not use.

## Database upgrade or recovery

Never reset or delete an unreadable database as an automatic repair. Stop all application processes, preserve the entire data directory (including any WAL/SHM files), and retain `.backup-*` files.

For recovery, put a verified SQLite-aware backup into a new empty directory, then run `profiles list --database <recovered-path>`. This validates/migrates the recovered copy without overwriting the original. After confirming profiles and settings, select that path for subsequent commands. App-created backups contain a consistent standalone database; arbitrary copies of a live `.db` may not.

`DatabaseVersionMismatch` means the file includes migrations unknown to this application. Use the compatible newer app version or a known pre-upgrade backup. This version refuses to downgrade or write to that file.

`InterruptedMigration` means an EF migration lock remains. No autostart occurs. Prefer recovering from a verified pre-upgrade backup. If repairing in place with a SQLite tool, first establish that all app instances are stopped, preserve a consistent backup, and inspect the schema/migration history. Only after verifying the database's migration state should an abandoned `__EFMigrationsLock` be cleared according to [Microsoft's recovery guidance](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations#handling-abandoned-locks). The application never clears it blindly.

Check folder permissions and disk capacity for write errors. A later failure to save the last bound port produces `LastPortNotSaved`; the running listener remains usable. Configuration edits should be retried after storage is repaired.

## Running verification

The test host uses localhost sockets and named pipes. Restricted execution environments may block the test host from connecting even before test discovery. In that case, run the tests in a normal developer terminal rather than increasing the connection timeout.

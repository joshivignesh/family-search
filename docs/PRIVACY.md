# Privacy Policy — Family Meta-Search & Search Memory Ledger

Version: 0.3.0 (phase_10). Applies to the family-search app (local/Tailscale Serve, single-family deployment).
This document describes **enforced behavior**, and labels planned controls explicitly as *Planned (not yet implemented)*.

## Scope

The app is a private family search tool. It is NOT a public service. All stored data lives on the family's own host.

Third-party transmission:
- **Every search** sends the query string to the enabled search providers (Serper for Google, Perplexity). No user identity, history, notes, or preferences are sent to those providers.
- **Only when you click Synthesize or Smart rerank** (with "AI features on") does the app call the selected OpenRouter or Fireworks model with your query and the displayed result titles, URLs, and snippets, truncated to a bounded payload. No notes, ratings, history, or user identity are included. Disable "AI features" in the UI to block those buttons entirely.
- **Catalog refresh** fetches public metadata from `models.dev` and `ollama.com`; no user data is included.

## Data collected

Per user (scope `family-search/u/<user-id>`):
- Search events: query text, timestamp, providers used, mode, lens, model id, result count, topics, clicked URL (recorded when you click a result link), optional note/rating, and a stored result snapshot (titles, URLs, snippets, scores).
- Preferences: per-user domain rules (boost|demote|pin|block).
- Identity: email (from authenticator header), display name, and role (admin/member/child) — identity metadata only.

Never collected: precise location, device identifiers beyond authenticated session, payment data, passwords.

## Identity & access

- Identity source: `X-Forwarded-Email` header from Tailscale/authenticator; demo default `demo@family.local`.
- Roles: `admin` (family owner), `member` (adult family member), `child` (minor). `ADMIN_EMAILS` grants admin role in addition to the family policy.
- Email allowlist: only emails on the allowlist in `config/family-policy.json` (template `family-policy.example.json`) can authenticate in live mode; all others are rejected with `403`. In demo mode the placeholder `demo@family.local` admin and arbitrary `demo+name@...` member identities are accepted.
- `GET /api/health` is intentionally unauthenticated (container `HEALTHCHECK`); it returns only booleans and catalog metadata, no user data.
- Identity response (`GET /api/identity`) exposes `userId`, `email`, `displayName`, `role`.
- Local loopback access without an auth header resolves to `demo@family.local` (admin) so the app is usable directly at `http://127.0.0.1:5080`; Docker bridge local access requires explicit `ALLOW_LOCAL_ADMIN=true` (default false). Tailscale requests still require `X-Forwarded-Email` and fail closed without it.

## Segregation

- Every table carries `user_id`; Postgres RLS policy: `USING (user_id = current_setting('app.user_id', true))`.
- AGE memory writes/reads (when `AGE_MIRROR_URL` is configured) always pass `scope=family-search/u/<user-id>`; no cross-scope reads.
- A history query for user A must never return user B's events; cross-user `PATCH`/`DELETE` returns `404`.

## Parental control

- `child` role: 90-day retention (vs 180 days for admin/member), restricted providers from `policy.providers.child_allowed`, and model calls blocked unless `policy.models.child_allowed` explicitly lists the chosen model (empty by default = blocked).
- Admins see family aggregate counts (event counts, topic/provider frequency, retentionDays) — **never** private query contents, notes, or clicked URLs.
- *Planned (not yet implemented):* parents-visible child ledger reads/erasure and admin delete-any-user-data through Postgres RLS admin bypass.

## Consent & sharing

- *Planned (not yet implemented):* explicit opt-in "share to family vault" events, vault copy/mirror/revoke endpoints, and tombstoned aggregate counts. No sharing endpoints or vault scope exist yet; nothing is shared silently.
- Admins see aggregate counts only, as stated above.

## Retention & deletion

- Retention is enforced at startup and on search (default: 180 days for admin/member, 90 days for children). Events older than retention are purged automatically.
- Users can delete their own events via `DELETE /api/history/{eventId}` and filter history by date range, query, and topic.
- *Planned (not yet implemented):* admin delete-any-user-data and AGE mirror `forget`/purge on deletion. Deleting a JSON-store event removes it from the local history file; if an AGE mirror was configured, its mirrored memory is not yet forgotten automatically.
- Model catalog refresh (models.dev + Ollama tags + retirement list) is not user data and is not retained per user.

## Non-negotiables

- No secrets in the repo; no key values in files; `.env.example` placeholders only.
- No Docker/VPN/service mutation during implementation.
- Offline demo mode runs and is verifiable with zero keys; it uses `demo@family.local` and a local JSON file store under `.data/` (not Postgres; not a zero-persistence in-memory store).

# Privacy Policy — Family Meta-Search & Search Memory Ledger

Version: 0.2.0 (phase_2). Applies to the family-search app (local/Tailscale Serve, single-family deployment).

## Scope

The app is a private family search tool. It is NOT a public service. All data lives on the family's own host; no data is sent to any third party except the search providers (Serper/Perplexity) when a search is executed, and only the user's query string is transmitted (never user identity, history, or notes).

## Data collected

Per user (scope `family-search/u/<user-id>`):
- Search events: query text, timestamp, providers used, model id, result count, topics, clicked URL, optional note/rating.
- Preferences: per-user domain rules (boost|demote|pin|block).
- Identity: email (from authenticator header) and role (admin/member/child) — stored as identity metadata only.

Never collected: precise location, device identifiers beyond authenticated session, payment data, passwords.

## Identity & access

- Identity source: `X-Forwarded-Email` header from Tailscale/authenticator; demo default `demo@family.local`.
- Roles: `admin` (family owner), `member` (adult family member), `child` (minor).
- Email allowlist: only emails on the allowlist in `family-policy.example.json` (config `family-policy.json`) can authenticate; all other requests are rejected.
- Identity response (`GET /api/identity`) exposes `userId`, `email`, `role` only.

## Segregation

- Every table carries `user_id`; Postgres RLS policy: `USING (user_id = current_setting('app.user_id', true))`.
- AGE memory writes/reads always pass `scope=family-search/u/<user-id>`; no cross-scope reads.
- A history query for user A must never return user B's events.

## Parental control

- `child` role: search history and ledger entries are parents-visible (aggregates/counts), not child-editable without admin approval.
- `child` role may be restricted to an allowlist/blocklist of providers and models.
- Admins can view aggregate counts (event counts, topic frequency) — never private query contents, notes, or clicked URLs.

## Consent & sharing

- Family vault sharing is explicit opt-in per user: "share to family vault". Default is OFF.
- Only explicitly opted-in events are copied/mirrored into the family vault scope; private history is never copied silently.
- Admins see aggregate counts across the family (never private contents) unless a user explicitly shares.

## Retention & deletion

- Retention is configurable per role (default: 180 days for members, 90 days for children). Events older than retention are purged automatically.
- Deletion: user can delete own events via API; admin can delete any user's events or the whole account (GDPR-style erasure).
- On deletion, the ledger event, associated memory-scope entries, and notes are removed; tombstoned aggregate count is kept only if sharing was opted in.
- Model catalog refresh (models.dev + Ollama tags + retirement list) is not user data and is not retained per user.

## Non-negotiables

- No secrets in the repo; no key values in files; `.env.example` placeholders only.
- No Docker/VPN/service mutation during implementation.
- Offline demo mode must run and be verifiable with zero keys; demo mode uses `demo@family.local` and an in-memory/zero-persistence store.

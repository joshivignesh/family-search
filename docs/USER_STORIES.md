# User Stories — Family Meta-Search & Search Memory Ledger

Roles: `admin` (family owner), `member` (adult), `child` (minor). Placeholder emails only (`@family.example`).

### US-01 — Member runs a search and sees results
As a member, I want to run a query that returns ranked results so I can get an answer quickly.
Acceptance: `POST /api/search` returns 200 with `query`, `mode`, `elapsedMs`, `eventId`, `results[]` (title/url/snippet/domain/score/parts/seenIn/date) and `providers[]`; event is persisted to my ledger scope.

### US-02 — Dynamic curated top-10 model picker
As a member, I want the model picker to show the current curated top-10 catalog (4 free, then 6 cheap & efficient recent models from models.dev + Ollama tags + retirement list) so I never hardcode model IDs.
Acceptance: `GET /api/models` returns `top10[]` (free-first, 4 free + 6 cheap paid, 90-day window) with id/provider/label/costInput/costOutput/releasedAt/badges/available, plus the honest full scored `all[]` count for catalog transparency; catalog is refreshed, not hardcoded; retirement list hides retired models.

### US-02b — AI features kill switch
As a member, I want to disable AI features so no paid model calls can happen even accidentally.
Acceptance: toggling "AI features off" hides Synthesize and Smart rerank and shows an "AI features off" status; preference persists per browser; ordinary search still works.

### US-03 — Browse date/topic-filtered history
As a member, I want to filter my history by date range, topic, and query so I can find past searches.
Acceptance: `GET /api/history?userId=&from=&to=&topic=&q=&limit=` returns only my events, filterable by from/to/topic/q; results are scoped to `family-search/u/<user-id>`.

### US-04 — Replay a past search
As a member, I want to re-run a historical event with the same query and model so I can verify or refresh results.
Acceptance: replay of an event creates a NEW event (does not overwrite the original); original remains in history; response returns new eventId with same query.

### US-05 — Per-user segregation of history
As a member, I want my history isolated from other family members so nothing private leaks.
Acceptance: history query for user A never returns user B events (RLS `app.user_id` enforced); identity header change swaps scope; cross-scope read fails.

### US-06 — Admin sees aggregate counts only
As an admin, I want aggregate search counts across the family without seeing private query contents so I can oversee usage.
Acceptance: admin aggregate endpoint returns counts by user/topic/provider, not per-event query/note/clickedUrl; private contents never exposed.

### US-07 — Opt-in family vault sharing (consent) — PLANNED, NOT IMPLEMENTED
As a member, I want to opt in to share my ledger events into a family vault so my family can see them.
Status: no vault sharing endpoints or family vault scope exist yet; `docs/PRIVACY.md` states this explicitly. Acceptance criteria for implementation: sharing OFF by default; explicit opt-in and revocation; only opted-in events enter the family vault scope; revoke removes copies and returns to private-only.

### US-08 — Child role restrictions and parental visibility
As a parent of a child, I want child-role events restricted to allowlisted providers/models and visible in aggregate so I can supervise safely.
Acceptance: child requests are limited to the child allowlist; child queries/notes are not displayed to other child users; admin aggregate view shows child counts only; admins can revoke or delete child events.

### US-09 — Retention and deletion
As a family member, I want my events purged after a configurable retention period and deletable on request so stale data does not linger.
Acceptance: events older than retention are removed automatically; delete endpoint removes the event and its memory-scope entries; tombstoned aggregates kept only if vault sharing was opted in.

### US-10 — Preferences (domain rules)
As a member, I want to set per-user domain rules (boost|demote|pin|block) so results align with my standards.
Acceptance: `GET|POST|DELETE /api/preferences` persists and reads rules scoped to my userId; rules apply to ranking; rules are not shared across users.

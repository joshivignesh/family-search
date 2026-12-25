# Storage — family-search

## Data model

PostgreSQL + pgvector (schema in `db/schema.sql`). Identity source: `X-Forwarded-Email` header → resolved `user_id`; every request sets `app.user_id` (via `SET LOCAL app.user_id`) so RLS policies filter rows.

| Table | Purpose |
|---|---|
| `users` | user_id, email, role (member|admin), created_at, last_seen_at |
| `search_events` | Search Memory Ledger: query, created_at, providers[], model_id, result_count, clicked_url, note, rating, topics[], embedding vector(1536) |
| `result_snapshots` | Per-event provider result snapshots (title, url, snippet, domain, score, JSONB payload) |
| `topic_clusters` | Aggregated per-user topic clusters (centroid vector, event_count) |
| `domain_preferences` | Per-user boost/demote/pin/block domain rules |
| `model_catalog_cache` | Dynamic model catalog cache (never hardcode model IDs); readable by all sessions |
| `family_shares` | Opt-in family-vault shares (owner → target), revoked via revoked_at |

Indexes: `user_id, created_at` composite on search_events/result_snapshots, GIN on `topics`, HNSW vector indexes on `search_events.embedding` and `topic_clusters.centroid`. RLS: every table has policies using `current_setting('app.user_id', true)`.

## AGE memory mirror

The AGE memory API (`http://127.0.0.1:8765`) receives every ledger write and every search lookup, scoped to `family-search/u/<user-id>`:

- Write path: `POST /memories` with `{ "scope": "family-search/u/<user-id>", ... }` for each search event.
- Read path: `POST /memories/search` with the same scope; never cross-scope.

Retention and forget semantics (for the mirror, mirroring the ledger):

- Retention: per-user event history is retained by default; AGE entries for a user expire/are dropped only when that user's ledger is cleared (forget request).
- Forget: `POST /memories/search` returning nothing after deletion; never share one user's scope to another. Deleting a user cascades from `users` (`ON DELETE CASCADE`) which purges their events, snapshots, clusters, preferences and shares. AGE mirror entries for that scope must be deleted separately (scope-level delete, e.g. via the AGE API for `family-search/u/<user-id>`).
- Deletion of a single event removes its `result_snapshots` via `ON DELETE CASCADE`.

Family sharing is explicit opt-in only (`family_shares` row); admin sees aggregate counts only, not private query contents.

## Backup and rollback

Backup (logical, per-schema):

```bash
pg_dump -h <host> -U <user> -Fc family-search > family-search-$(date +%F).dump
```

Restore / rollback:

```bash
dropdb family-search && createdb family-search
pg_restore -h <host> -U <user> -d family-search family-search-<date>.dump
```

Rollback of schema migrations: re-apply the prior `db/schema.sql` revision from git (`git log -- db/schema.sql`), or restore the nearest pre-change logical dump. Do NOT edit RLS policies or constraints in-place without a dump first.

AGE mirror backup: snapshot the AGE store via the configured AGE-side export for scope `family-search/u/*` — not part of this schema's pg_dump; document the mirror export alongside the Postgres dump.

## Verify

```bash
psql -h <host> -d family-search -c "SELECT tablename FROM pg_tables WHERE schemaname='public';"
psql -h <host> -d family-search -c "SELECT * FROM search_events WHERE user_id = current_setting('app.user_id');"
```

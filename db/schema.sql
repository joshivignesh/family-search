-- family-search PostgreSQL + pgvector schema
-- Identity: X-Forwarded-Email header -> app.user_id (set per request via SET LOCAL app.user_id)
-- Every table carries user_id and has RLS enabled.

CREATE EXTENSION IF NOT EXISTS vector;
CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- Users
CREATE TABLE IF NOT EXISTS users (
    user_id          TEXT PRIMARY KEY,
    email            TEXT NOT NULL UNIQUE,
    role             TEXT NOT NULL DEFAULT 'member' CHECK (role IN ('member', 'admin', 'child')),
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_seen_at     TIMESTAMPTZ
);

-- Search events (Search Memory Ledger core)
CREATE TABLE IF NOT EXISTS search_events (
    event_id        UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         TEXT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    query           TEXT NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    providers       TEXT[] NOT NULL DEFAULT '{}',
    model_id        TEXT,
    result_count    INTEGER NOT NULL DEFAULT 0,
    clicked_url     TEXT,
    note            TEXT,
    rating          SMALLINT CHECK (rating IS NULL OR (rating BETWEEN 0 AND 5)),
    topics          TEXT[] NOT NULL DEFAULT '{}',
    embedding       vector(1536),
    idempotency_key TEXT
);

-- Result snapshots (verbatim SERP/answer snapshots per event)
CREATE TABLE IF NOT EXISTS result_snapshots (
    snapshot_id     UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         TEXT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    event_id        UUID NOT NULL REFERENCES search_events(event_id) ON DELETE CASCADE,
    provider        TEXT NOT NULL,
    title           TEXT,
    url             TEXT,
    snippet         TEXT,
    domain          TEXT,
    score           DOUBLE PRECISION,
    payload         JSONB NOT NULL DEFAULT '{}',
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Topic clusters (aggregated topic groupings per user)
CREATE TABLE IF NOT EXISTS topic_clusters (
    cluster_id      UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         TEXT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    name            TEXT NOT NULL,
    centroid        vector(1536),
    event_count     INTEGER NOT NULL DEFAULT 0,
    last_seen_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (user_id, name)
);

-- Domain preferences (boost|demote|pin|block)
CREATE TABLE IF NOT EXISTS domain_preferences (
    preference_id   UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         TEXT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    domain          TEXT NOT NULL,
    rule            TEXT NOT NULL CHECK (rule IN ('boost', 'demote', 'pin', 'block')),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (user_id, domain)
);

-- Model catalog cache (dynamic, never hardcoded model IDs)
CREATE TABLE IF NOT EXISTS model_catalog_cache (
    model_id        TEXT PRIMARY KEY,
    provider        TEXT NOT NULL,
    label           TEXT NOT NULL,
    cost_input      DOUBLE PRECISION,
    cost_output     DOUBLE PRECISION,
    released_at     DATE,
    badges          TEXT[] NOT NULL DEFAULT '{}',
    available       BOOLEAN NOT NULL DEFAULT true,
    source          TEXT NOT NULL DEFAULT 'models.dev',
    fetched_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Family shares (explicit opt-in sharing only)
CREATE TABLE IF NOT EXISTS family_shares (
    share_id        UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    owner_user_id   TEXT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
    target_user_id  TEXT REFERENCES users(user_id) ON DELETE CASCADE,
    scope           TEXT NOT NULL DEFAULT 'family-vault',
    event_id        UUID REFERENCES search_events(event_id) ON DELETE CASCADE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    revoked_at      TIMESTAMPTZ
);

-- Indexes: user_id + created_at
CREATE INDEX IF NOT EXISTS idx_search_events_user_created ON search_events(user_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_result_snapshots_user_created ON result_snapshots(user_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_result_snapshots_event ON result_snapshots(event_id);
CREATE INDEX IF NOT EXISTS idx_topic_clusters_user_last ON topic_clusters(user_id, last_seen_at DESC);
CREATE INDEX IF NOT EXISTS idx_domain_preferences_user ON domain_preferences(user_id);
CREATE INDEX IF NOT EXISTS idx_family_shares_owner ON family_shares(owner_user_id);
CREATE INDEX IF NOT EXISTS idx_family_shares_target ON family_shares(target_user_id);

-- GIN on topics array
CREATE INDEX IF NOT EXISTS idx_search_events_topics_gin ON search_events USING GIN (topics);

-- HNSW vector index on search_events.embedding
CREATE INDEX IF NOT EXISTS idx_search_events_embedding_hnsw ON search_events USING hnsw (embedding vector_cosine_ops);
CREATE INDEX IF NOT EXISTS idx_topic_clusters_centroid_hnsw ON topic_clusters USING hnsw (centroid vector_cosine_ops);

-- RLS
ALTER TABLE users ENABLE ROW LEVEL SECURITY;
ALTER TABLE search_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE result_snapshots ENABLE ROW LEVEL SECURITY;
ALTER TABLE topic_clusters ENABLE ROW LEVEL SECURITY;
ALTER TABLE domain_preferences ENABLE ROW LEVEL SECURITY;
ALTER TABLE model_catalog_cache ENABLE ROW LEVEL SECURITY;
ALTER TABLE family_shares ENABLE ROW LEVEL SECURITY;

-- Per-user isolation policy template (USING user_id = current_setting('app.user_id', true))
CREATE POLICY users_select_own ON users
    FOR SELECT USING (user_id = current_setting('app.user_id', true));
CREATE POLICY users_insert_self ON users
    FOR INSERT WITH CHECK (user_id = current_setting('app.user_id', true));
CREATE POLICY users_update_own ON users
    FOR UPDATE USING (user_id = current_setting('app.user_id', true));

CREATE POLICY search_events_select_own ON search_events
    FOR SELECT USING (user_id = current_setting('app.user_id', true));
CREATE POLICY search_events_insert_self ON search_events
    FOR INSERT WITH CHECK (user_id = current_setting('app.user_id', true));
CREATE POLICY search_events_update_own ON search_events
    FOR UPDATE USING (user_id = current_setting('app.user_id', true));
CREATE POLICY search_events_delete_own ON search_events
    FOR DELETE USING (user_id = current_setting('app.user_id', true));

CREATE POLICY result_snapshots_select_own ON result_snapshots
    FOR SELECT USING (user_id = current_setting('app.user_id', true));
CREATE POLICY result_snapshots_insert_self ON result_snapshots
    FOR INSERT WITH CHECK (user_id = current_setting('app.user_id', true));
CREATE POLICY result_snapshots_delete_own ON result_snapshots
    FOR DELETE USING (user_id = current_setting('app.user_id', true));

CREATE POLICY topic_clusters_select_own ON topic_clusters
    FOR SELECT USING (user_id = current_setting('app.user_id', true));
CREATE POLICY topic_clusters_insert_self ON topic_clusters
    FOR INSERT WITH CHECK (user_id = current_setting('app.user_id', true));
CREATE POLICY topic_clusters_update_own ON topic_clusters
    FOR UPDATE USING (user_id = current_setting('app.user_id', true));

CREATE POLICY domain_preferences_select_own ON domain_preferences
    FOR SELECT USING (user_id = current_setting('app.user_id', true));
CREATE POLICY domain_preferences_insert_self ON domain_preferences
    FOR INSERT WITH CHECK (user_id = current_setting('app.user_id', true));
CREATE POLICY domain_preferences_update_own ON domain_preferences
    FOR UPDATE USING (user_id = current_setting('app.user_id', true));
CREATE POLICY domain_preferences_delete_own ON domain_preferences
    FOR DELETE USING (user_id = current_setting('app.user_id', true));

-- model_catalog_cache is a shared, read-mostly reference table.
CREATE POLICY model_catalog_cache_read ON model_catalog_cache
    FOR SELECT USING (true);

-- family_shares: owner can see own shares; target can see shares directed at it.
CREATE POLICY family_shares_select_self ON family_shares
    FOR SELECT USING (
        owner_user_id = current_setting('app.user_id', true)
        OR target_user_id = current_setting('app.user_id', true)
    );
CREATE POLICY family_shares_insert_self ON family_shares
    FOR INSERT WITH CHECK (owner_user_id = current_setting('app.user_id', true));
CREATE POLICY family_shares_update_own ON family_shares
    FOR UPDATE USING (owner_user_id = current_setting('app.user_id', true));

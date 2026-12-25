-- family-search seed data: demo placeholder users only (no real PII)
-- Do NOT put real emails here. Placeholder emails end with .example.local.

INSERT INTO users (user_id, email, role)
VALUES
    ('demo-user-1', 'demo.alex@example.local',   'admin'),
    ('demo-user-2', 'demo.sam@example.local',    'member'),
    ('demo-user-3', 'demo.riley@example.local',  'member'),
    ('demo-user-4', 'demo.jordan@example.local',  'member')
ON CONFLICT (user_id) DO NOTHING;

INSERT INTO domain_preferences (user_id, domain, rule)
VALUES
    ('demo-user-1', 'en.wikipedia.org', 'boost'),
    ('demo-user-2', 'example.org',      'demote')
ON CONFLICT (user_id, domain) DO NOTHING;

-- Placeholder search event (fully synthetic, no real query text)
INSERT INTO search_events (user_id, query, providers, model_id, result_count, topics, rating)
VALUES (
    'demo-user-1',
    'demo: sample family event planning',
    '{serper,perplexity}',
    'demo-model-placeholder',
    3,
    '{planning,family}',
    4
);

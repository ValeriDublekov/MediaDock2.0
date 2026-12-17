WITH oscar_categories AS (
    SELECT ceremony, canonical_category, category, count(*) AS nominations,
           count(*) FILTER (WHERE is_winner) AS winners
    FROM public.oscar_nominations
    GROUP BY ceremony, canonical_category, category
), golden_globe_categories AS (
    SELECT award.id AS award_id, award.name, award.category_key, title.year AS ceremony_year,
           count(nomination.id) AS nominations, count(*) FILTER (WHERE nomination.winner) AS winners
    FROM public.golden_globe_awards AS award
    LEFT JOIN public.golden_globe_nominations AS nomination ON nomination.award_id = award.id
    LEFT JOIN public.golden_globe_titles AS title ON title.id = nomination.golden_globe_title_id
    GROUP BY award.id, award.name, award.category_key, title.year
), golden_globe_collisions AS (
    SELECT nomination.award_id, title.year AS ceremony_year, title.id AS title_id, title.title, title.nominee_type,
           array_agg(nomination.id ORDER BY nomination.id) AS nomination_ids,
           array_agg(nomination.winner ORDER BY nomination.id) AS outcomes
    FROM public.golden_globe_nominations AS nomination
    JOIN public.golden_globe_titles AS title ON title.id = nomination.golden_globe_title_id
    GROUP BY nomination.award_id, title.year, title.id, title.title, title.nominee_type
    HAVING count(*) > 1
), oscar_candidates AS (
    SELECT nomination.id, nomination.ceremony, nomination.canonical_category, movie.stable_key,
           coalesce('imdb:' || movie.imdb_id, 'title:' || movie.normalized_title || '|' || movie.film_year, movie.stable_key) AS work_key,
           coalesce(nullif(btrim(nomination.nominee_ids), ''), btrim(nomination.name)) AS nominee_key,
           btrim(nomination.nominees) AS nominees, btrim(nomination.detail) AS detail, nomination.is_winner
    FROM public.oscar_nominations AS nomination
    JOIN public.oscar_movies AS movie ON movie.id = nomination.oscar_movie_id
), oscar_collisions AS (
    SELECT ceremony, canonical_category, work_key, nominee_key, nominees, detail,
           array_agg(id ORDER BY id) AS nomination_ids, array_agg(stable_key ORDER BY id) AS film_stable_keys,
           array_agg(is_winner ORDER BY id) AS outcomes
    FROM oscar_candidates
    GROUP BY ceremony, canonical_category, work_key, nominee_key, nominees, detail
    HAVING count(*) > 1
), golden_globe_manual_links AS (
    SELECT id, title, year AS ceremony_year, nominee_type, imdb_id, imdb_id_version
    FROM public.golden_globe_titles
    WHERE is_imdb_id_manual
), golden_globe_manual_link_collisions AS (
    SELECT title, nominee_type, array_agg(DISTINCT imdb_id ORDER BY imdb_id) AS imdb_ids
    FROM golden_globe_manual_links
    WHERE imdb_id IS NOT NULL
    GROUP BY title, nominee_type
    HAVING count(DISTINCT imdb_id) > 1
), oscar_unlinked_nominations AS (
    SELECT id, ceremony, category, canonical_category, name, nominees, nominee_ids, detail
    FROM public.oscar_nominations
    WHERE oscar_movie_id IS NULL
), unreferenced_source_titles AS (
    SELECT 'oscar' AS source, movie.id, movie.film_title AS title, movie.imdb_id
    FROM public.oscar_movies AS movie
    WHERE NOT EXISTS (SELECT FROM public.oscar_nominations AS nomination WHERE nomination.oscar_movie_id = movie.id)
    UNION ALL
    SELECT 'golden_globes', title.id, title.title, title.imdb_id
    FROM public.golden_globe_titles AS title
    WHERE NOT EXISTS (SELECT FROM public.golden_globe_nominations AS nomination WHERE nomination.golden_globe_title_id = title.id)
), inventory AS (
    SELECT 'oscar_categories' AS section, to_jsonb(row) AS item FROM oscar_categories AS row
    UNION ALL SELECT 'golden_globe_categories', to_jsonb(row) FROM golden_globe_categories AS row
    UNION ALL SELECT 'golden_globe_collisions', to_jsonb(row) FROM golden_globe_collisions AS row
    UNION ALL SELECT 'oscar_collisions', to_jsonb(row) FROM oscar_collisions AS row
    UNION ALL SELECT 'golden_globe_manual_links', to_jsonb(row) FROM golden_globe_manual_links AS row
    UNION ALL SELECT 'golden_globe_manual_link_collisions', to_jsonb(row) FROM golden_globe_manual_link_collisions AS row
    UNION ALL SELECT 'oscar_unlinked_nominations', to_jsonb(row) FROM oscar_unlinked_nominations AS row
    UNION ALL SELECT 'unreferenced_source_titles', to_jsonb(row) FROM unreferenced_source_titles AS row
    UNION ALL SELECT 'aliases', to_jsonb(row) FROM (
        SELECT award_source, raw_name, category_key FROM public.award_category_aliases
    ) AS row
    UNION ALL SELECT 'weights', to_jsonb(row) FROM (
        SELECT award_source, category_key, win_points, nomination_points, is_override FROM public.recommendation_award_weights
    ) AS row
    UNION ALL SELECT 'default_weights', to_jsonb(row) FROM (
        SELECT oscar_win_points, oscar_nom_points, gg_win_points, gg_nom_points FROM public.general_recommendation_settings WHERE id = 1
    ) AS row
)
SELECT section, item FROM inventory ORDER BY section, item;
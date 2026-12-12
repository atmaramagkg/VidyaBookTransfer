namespace VidyaTransfer.Core;

/// <summary>The empty format-v2 schema, identical to <c>SCHEMA</c> in the Python writer.</summary>
public static class VidyaSchema
{
    public const string Sql = """
        CREATE TABLE db_meta (id INTEGER PRIMARY KEY, key TEXT UNIQUE NOT NULL, value TEXT);
        CREATE TABLE content_tree (id INTEGER PRIMARY KEY, parent_id INTEGER, type TEXT NOT NULL,
            item_id INTEGER NOT NULL UNIQUE, slug TEXT, is_page INTEGER NOT NULL DEFAULT 0,
            sort_order INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX idx_content_tree_parent ON content_tree(parent_id, sort_order);
        CREATE INDEX idx_content_tree_item ON content_tree(item_id);
        CREATE UNIQUE INDEX idx_content_tree_slug_per_parent ON content_tree(parent_id, slug) WHERE slug IS NOT NULL;
        CREATE TABLE url_paths (url_path TEXT PRIMARY KEY, type TEXT NOT NULL, item_id INTEGER NOT NULL UNIQUE);
        CREATE INDEX idx_url_paths_item ON url_paths(item_id);
        CREATE TABLE books (id INTEGER PRIMARY KEY, title TEXT, short_title TEXT, medium_title TEXT, type TEXT,
            has_advanced_view INTEGER NOT NULL DEFAULT 0, cover BLOB, parent_id INTEGER);
        CREATE TABLE chapters (id INTEGER PRIMARY KEY, title TEXT, chapter_title TEXT, short_title TEXT, medium_title TEXT,
            has_advanced_view INTEGER NOT NULL DEFAULT 0, parent_id INTEGER);
        CREATE TABLE verses (id INTEGER PRIMARY KEY, title TEXT, short_title TEXT, medium_title TEXT, excerpt TEXT, parent_id INTEGER);
        CREATE TABLE sections (id INTEGER PRIMARY KEY, title TEXT, short_title TEXT, medium_title TEXT, parent_id INTEGER);
        CREATE TABLE footnote_containers (id INTEGER PRIMARY KEY, title TEXT, short_title TEXT, medium_title TEXT, parent_id INTEGER);
        CREATE TABLE transcripts (id INTEGER PRIMARY KEY, title TEXT, location TEXT, date TEXT, parent_id INTEGER);
        CREATE TABLE letters (id INTEGER PRIMARY KEY, title TEXT, location TEXT, date TEXT, parent_id INTEGER);
        CREATE TABLE records (id INTEGER PRIMARY KEY, content_type TEXT NOT NULL, content TEXT NOT NULL);
        CREATE TABLE image_assets (id INTEGER PRIMARY KEY, data BLOB NOT NULL, mime TEXT NOT NULL DEFAULT 'image/webp',
            width INTEGER, height INTEGER, label TEXT, default_alt TEXT);
        CREATE TABLE images (id INTEGER PRIMARY KEY, asset_id INTEGER, caption TEXT, alt TEXT,
            size TEXT NOT NULL DEFAULT 'full', max_height INTEGER, align TEXT NOT NULL DEFAULT 'center');
        CREATE INDEX idx_images_asset ON images(asset_id);
        CREATE TABLE authors (id INTEGER PRIMARY KEY, name TEXT NOT NULL, bio TEXT, photo BLOB);
        CREATE TABLE author_links (id INTEGER PRIMARY KEY, type TEXT NOT NULL, item_id INTEGER NOT NULL,
            author_id INTEGER NOT NULL, role TEXT NOT NULL DEFAULT 'author');
        CREATE INDEX idx_author_links_item ON author_links(type, item_id);
        CREATE INDEX idx_author_links_author ON author_links(author_id);
        CREATE VIRTUAL TABLE search_index USING fts5(item_id UNINDEXED, type UNINDEXED, title, url_path, content,
            tokenize = 'unicode61 remove_diacritics 2');
        """;
}

//! The recipient only needs a browser. All links work without scripts or remote assets.
use crate::files::Entry;
use percent_encoding::{NON_ALPHANUMERIC, utf8_percent_encode};
use std::fmt::Write;
use std::time::{Duration, SystemTime};

pub struct Page<'a> {
    pub name: &'a str,
    pub base: &'a str,
    pub relative: &'a str,
    pub entry: &'a Entry,
    pub children: &'a [Entry],
    pub page: usize,
    pub remaining: Duration,
    pub access: &'a str,
}

const STYLE: &str = include_str!("guest/style.css");
const ICONS: &str = include_str!("guest/icons.svg");
const PAGE_SIZE: usize = 100;

fn shell(title: &str, body: &str) -> String {
    format!(
        r##"<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta name="robots" content="noindex,nofollow">
<title>{title} · Clutch</title>
<style>{STYLE}</style>
</head>
<body>
{ICONS}
<header>
  <div class="brand"><svg aria-hidden="true"><use href="#logo"/></svg>Clutch</div>
  <span class="direct"><svg aria-hidden="true"><use href="#peers"/></svg>Direct transfer</span>
</header>
<main>{body}</main>
</body>
</html>"##
    )
}

pub fn unavailable() -> String {
    shell(
        "Share unavailable",
        r##"<section class="panel single">
<svg class="hero" aria-hidden="true"><use href="#unavailable"/></svg>
<h1>Share unavailable</h1>
<p>This link may have expired or the item may have moved. Ask the sender for a new link.</p>
</section>"##,
    )
}

pub fn render(page: Page<'_>) -> String {
    let folder = page.entry.is_dir;
    let can_download = matches!(page.access, "download" | "archive");
    let name = if page.relative.is_empty() {
        page.name
    } else {
        &page.entry.name
    };
    let (layout, title, detail) = if folder {
        let count = page.children.len();
        let items = if count == 1 {
            "1 item".to_owned()
        } else {
            format!("{count} items")
        };
        ("directory", "Shared folder", items)
    } else {
        ("single", "Shared file", size(page.entry.size))
    };
    let mut body = format!(r#"<section class="panel {layout}">"#);
    breadcrumbs(&mut body, &page);
    let icon = icon(page.entry);
    let name = escape(name);
    let expires = expires(page.remaining);
    write!(
        body,
        r##"<div class="summary">
<svg class="hero" aria-hidden="true"><use href="#{icon}"/></svg>
<div class="identity">
  <h1><bdi>{name}</bdi></h1>
  <div class="meta">{detail}<span aria-hidden="true">·</span><span class="expiry"><svg aria-hidden="true"><use href="#clock"/></svg>{expires}</span></div>
</div>"##
    ).unwrap();
    if !can_download {
        body.push_str(r#"<span class="access">Browse only</span>"#);
    } else if !folder || (page.access == "archive" && !page.children.is_empty()) {
        let (route, label) = if folder {
            ("zip", "Download ZIP")
        } else {
            ("download", "Download file")
        };
        let url = link(page.base, route, page.relative);
        write!(
            body,
            r##"<a class="button" href="{url}" download><svg aria-hidden="true"><use href="#download"/></svg>{label}</a>"##
        ).unwrap();
    }
    body.push_str("</div>");
    if folder {
        listing(&mut body, &page, can_download);
    }
    body.push_str("</section>");
    if can_download {
        body.push_str(
            "<footer>The sender needs to stay online until your download finishes.</footer>",
        );
    }
    shell(title, &body)
}

// Keep navigation compact even for a deep folder. The last link always goes up one level.
fn breadcrumbs(body: &mut String, page: &Page<'_>) {
    if page.relative.is_empty() {
        return;
    }
    body.push_str(r#"<nav class="parents" aria-label="Parent folders">"#);
    let root = link(page.base, "", "");
    write!(
        body,
        r#"<a href="{root}"><bdi>{}</bdi></a>"#,
        escape(page.name)
    )
    .unwrap();
    if let Some((parent, _)) = page.relative.rsplit_once('/') {
        let parent_name = parent.rsplit('/').next().unwrap();
        if parent.contains('/') {
            body.push_str(r#"<span aria-hidden="true">/ &nbsp;…</span>"#);
        }
        let url = link(page.base, "", parent);
        write!(
            body,
            r#"<span aria-hidden="true">/</span><a href="{url}"><bdi>{}</bdi></a>"#,
            escape(parent_name)
        )
        .unwrap();
    }
    body.push_str("</nav>");
}

fn listing(body: &mut String, page: &Page<'_>, can_download: bool) {
    if page.children.is_empty() {
        body.push_str(r#"<p class="empty">This folder is empty.</p>"#);
        return;
    }
    let total = page.children.len().div_ceil(PAGE_SIZE);
    let current = page.page.clamp(1, total);
    let first = (current - 1) * PAGE_SIZE;
    if total > 1 {
        pager(body, page, current, total);
    }
    body.push_str(r#"<div class="columns grid" aria-hidden="true"><span>Name</span><span class="date">Modified</span><span>Size</span></div><ul>"#);
    for entry in page.children[first..].iter().take(PAGE_SIZE) {
        let name = escape(&entry.name);
        let action = if entry.is_dir {
            Some(("", "Open folder", "next"))
        } else if can_download {
            Some(("download", "Download", "download"))
        } else {
            None
        };
        body.push_str("<li>");
        if let Some((route, label, _)) = action {
            let path = if page.relative.is_empty() {
                entry.name.clone()
            } else {
                format!("{}/{}", page.relative, entry.name)
            };
            let url = link(page.base, route, &path);
            let download = if entry.is_dir { "" } else { " download" };
            write!(
                body,
                r#"<a class="row grid" href="{url}"{download}><span class="sr">{label} </span>"#
            )
            .unwrap();
        } else {
            body.push_str(r#"<div class="row grid">"#);
        }
        let icon = icon(entry);
        let bytes = if entry.is_dir {
            String::new()
        } else {
            size(entry.size)
        };
        write!(
            body,
            r##"<span class="item"><svg aria-hidden="true"><use href="#{icon}"/></svg><bdi>{name}</bdi></span><span class="date">{}</span><span>{bytes}</span>"##,
            modified(entry.modified)
        ).unwrap();
        if let Some((_, _, glyph)) = action {
            write!(
                body,
                r##"<svg class="action" aria-hidden="true"><use href="#{glyph}"/></svg></a>"##
            )
            .unwrap();
        } else {
            body.push_str("</div>");
        }
        body.push_str("</li>");
    }
    body.push_str("</ul>");
    if total > 1 {
        pager(body, page, current, total);
    }
}

fn pager(body: &mut String, page: &Page<'_>, current: usize, total: usize) {
    let folder = link(page.base, "", page.relative);
    body.push_str(r#"<nav class="pager" aria-label="Folder pages">"#);
    if current > 1 {
        write!(
            body,
            r#"<a rel="prev" href="{folder}&amp;page={}">Previous</a>"#,
            current - 1
        )
        .unwrap();
    }
    write!(body, "<span>Page {current} of {total}</span>").unwrap();
    if current < total {
        write!(
            body,
            r#"<a rel="next" href="{folder}&amp;page={}">Next</a>"#,
            current + 1
        )
        .unwrap();
    }
    body.push_str("</nav>");
}

fn link(base: &str, route: &str, relative: &str) -> String {
    format!(
        "{}/{route}?path={}",
        escape(base),
        utf8_percent_encode(relative, NON_ALPHANUMERIC)
    )
}

fn escape(raw: &str) -> String {
    let mut html = String::with_capacity(raw.len());
    for ch in raw.chars() {
        match ch {
            '&' => html.push_str("&amp;"),
            '<' => html.push_str("&lt;"),
            '>' => html.push_str("&gt;"),
            '"' => html.push_str("&quot;"),
            '\'' => html.push_str("&#39;"),
            // Keep direction overrides from disguising a file extension.
            '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}' => html.push('�'),
            _ => html.push(ch),
        }
    }
    html
}

fn icon(entry: &Entry) -> &'static str {
    if entry.is_dir {
        return "folder";
    }
    let extension = entry.name.rsplit_once('.').map_or("", |(_, ext)| ext);
    match extension.to_ascii_lowercase().as_str() {
        "jpg" | "jpeg" | "heic" | "gif" | "png" | "avif" | "webp" | "svg" | "bmp" => "image",
        "mp4" | "m4v" | "mov" | "avi" | "webm" | "mkv" => "video",
        "wav" | "mp3" | "ogg" | "m4a" | "flac" | "aac" => "audio",
        "7z" | "rar" | "zip" | "gz" | "tar" => "archive",
        "pdf" => "pdf",
        "doc" | "docx" | "txt" | "md" | "odt" | "rtf" => "text",
        _ => "file",
    }
}

fn expires(remaining: Duration) -> String {
    let minutes = remaining.as_secs().div_ceil(60);
    let (major, minor, big, small) = match minutes {
        0 => return "Expired".to_owned(),
        1 if remaining.as_secs() < 60 => return "Expires in under a minute".to_owned(),
        1..60 => return format!("Expires in {minutes} min"),
        60..1440 => (minutes / 60, minutes % 60, "h", "m"),
        _ => (minutes / 1440, minutes % 1440 / 60, "d", "h"),
    };
    if minor == 0 {
        format!("Expires in {major}{big}")
    } else {
        format!("Expires in {major}{big} {minor}{small}")
    }
}

fn size(bytes: u64) -> String {
    if bytes < 1000 {
        return format!("{bytes} B");
    }
    let mut value = bytes as f64;
    for unit in ["KB", "MB", "GB", "TB", "PB", "EB"] {
        value /= 1000.;
        if value < 999.95 {
            return format!("{value:.1} {unit}");
        }
    }
    unreachable!()
}

fn modified(time: Option<SystemTime>) -> String {
    // HTTP-date supports 1970–9999. Some Windows files have timestamps outside this range.
    let Some(time) = time.filter(|t| {
        t.duration_since(SystemTime::UNIX_EPOCH)
            .is_ok_and(|age| age.as_secs() < 253_402_300_800)
    }) else {
        return "—".to_owned();
    };
    let date = httpdate::fmt_http_date(time);
    format!(r#"<span title="{date}">{}</span>"#, &date[5..16])
}

#[cfg(test)]
mod tests {
    use super::*;

    fn entry(name: &str, is_dir: bool) -> Entry {
        Entry {
            name: name.to_owned(),
            is_dir,
            size: 1234,
            modified: Some(SystemTime::UNIX_EPOCH),
        }
    }

    fn page<'a>(root: &'a Entry, children: &'a [Entry], access: &'a str) -> Page<'a> {
        Page {
            name: &root.name,
            base: "/s/example",
            relative: "",
            entry: root,
            children,
            page: 1,
            remaining: Duration::from_secs(3600),
            access,
        }
    }

    #[test]
    fn directory_links_respect_permissions() {
        let root = entry("Reports", true);
        let children = [entry("June", true), entry("review.pdf", false)];
        for access in ["browse", "download", "archive"] {
            let html = render(page(&root, &children, access));
            assert!(html.contains("/s/example/?path=June"));
            assert_eq!(
                html.contains("/s/example/download?path=review%2Epdf"),
                access != "browse"
            );
            assert_eq!(html.contains("/s/example/zip?path="), access == "archive");
            assert!(html.contains("01 Jan 1970"));
        }
    }

    #[test]
    fn names_are_html_safe_and_links_encode_full_paths_once() {
        let root = entry("July & August", true);
        let children = [entry("<script>+%23 ☀.txt", false)];
        let mut nested = page(&root, &children, "archive");
        nested.name = "Root";
        nested.relative = "Photos/July & August";
        let html = render(nested);
        assert!(html.contains("July &amp; August"));
        assert!(html.contains("&lt;script&gt;"));
        assert!(!html.contains("<script>"));
        assert!(html.contains("/s/example/?path=Photos"));
        assert!(html.contains("/s/example/zip?path=Photos%2FJuly%20%26%20August"));
        assert!(html.contains(
            "download?path=Photos%2FJuly%20%26%20August%2F%3Cscript%3E%2B%2523%20%E2%98%80%2Etxt"
        ));
        assert_eq!(escape("photo\u{202e}exe"), "photo�exe");
    }

    #[test]
    fn root_file_is_downloadable_with_empty_relative_path() {
        let file = entry("a+b.mp3", false);
        let html = render(page(&file, &[], "download"));
        assert!(html.contains("a+b.mp3"));
        assert!(html.contains("1.2 KB"));
        assert!(html.contains("Expires in 1h"));
        assert!(html.contains(r#"href="/s/example/download?path=""#));
        assert!(!html.contains("/zip?"));
        assert!(!html.contains("<nav"));
    }

    #[test]
    fn long_folders_have_bounded_pages_and_stable_navigation() {
        let root = entry("Large folder", true);
        let children: Vec<_> = (0..=PAGE_SIZE)
            .map(|i| entry(&format!("File {i}"), false))
            .collect();
        let mut request = page(&root, &children, "download");
        request.relative = "Large folder";
        request.page = 0;
        let first = render(request);
        assert_eq!(first.matches("<li>").count(), PAGE_SIZE);
        assert!(first.contains("Page 1 of 2"));
        assert!(first.contains("?path=Large%20folder&amp;page=2"));
        let mut request = page(&root, &children, "download");
        request.page = usize::MAX;
        let last = render(request);
        assert_eq!(last.matches("<li>").count(), 1);
        assert!(last.contains("Page 2 of 2"));
        assert!(last.contains("?path=&amp;page=1"));
    }
}

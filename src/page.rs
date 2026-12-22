//! The recipient only needs a browser. All links work without scripts or remote assets.
use crate::{
    files::Entry,
    http::{PreviewKind, preview_kind},
};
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
    pub can_write: bool,
    pub text_preview: Option<(&'a str, bool)>,
}

const STYLE: &str = include_str!("guest/style.css");
const ICONS: &str = include_str!("guest/icons.svg");
const PAGE_SIZE: usize = 100;
const MAX_THUMB_BYTES: u64 = 15 * 1024 * 1024;

fn browser_image(name: &str) -> bool {
    let ext = name.rsplit_once('.').map_or("", |(_, ext)| ext);
    matches!(
        ext.to_ascii_lowercase().as_str(),
        "jpg" | "jpeg" | "png" | "gif" | "webp" | "avif" | "bmp" | "ico"
    )
}

fn can_inline_preview(entry: &Entry) -> bool {
    if entry.is_dir {
        return false;
    }
    match preview_kind(&entry.name) {
        Some(PreviewKind::Image) => browser_image(&entry.name),
        Some(PreviewKind::Video | PreviewKind::Audio | PreviewKind::Pdf | PreviewKind::Text) => {
            true
        }
        None => false,
    }
}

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

pub fn pin_prompt(base: &str, next: &str, name: &str, wrong: bool) -> String {
    let action = format!("{}/unlock", escape(base));
    let escaped_name = escape(name);
    let escaped_next = escape(next);
    let error = if wrong {
        r#"<p class="pin-error">Incorrect PIN. Check the code on the sender's screen and try again.</p>"#
    } else {
        ""
    };
    let body = format!(
        r##"<section class="panel single">
<svg class="hero" aria-hidden="true"><use href="#lock"/></svg>
<h1><bdi>{escaped_name}</bdi></h1>
<p>Enter the 6-digit PIN shown on the sender's screen to unlock this share.</p>
<form class="pin-form" method="post" action="{action}">
  <input type="hidden" name="next" value="{escaped_next}">
  <input class="pin-input" type="text" name="pin" inputmode="numeric" pattern="[0-9\s\-]*" autocomplete="one-time-code" placeholder="000 000" maxlength="9" autofocus required aria-label="6-digit PIN">
  {error}
  <button class="button" type="submit">Unlock</button>
</form>
</section>"##
    );
    shell("Enter PIN", &body)
}

pub fn render(page: Page<'_>) -> String {
    let folder = page.entry.is_dir;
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
    let escaped_name = escape(name);
    let expires = expires(page.remaining);
    body.push_str(r#"<div class="summary">"#);

    if folder {
        write!(
            body,
            r##"<svg class="hero" aria-hidden="true"><use href="#{icon}"/></svg>"##
        )
        .unwrap();
    } else {
        render_file_preview(&mut body, &page, icon, &escaped_name);
    }

    let badge = if page.can_write {
        r#"<span aria-hidden="true">·</span><span class="badge">Read &amp; write</span>"#
    } else {
        ""
    };
    write!(
        body,
        r##"<div class="identity">
  <h1><bdi>{escaped_name}</bdi></h1>
  <div class="meta">{detail}<span aria-hidden="true">·</span><span class="expiry"><svg aria-hidden="true"><use href="#clock"/></svg>{expires}</span>{badge}</div>
</div>"##
    )
    .unwrap();

    if !folder {
        let url = link(page.base, "download", page.relative);
        write!(
            body,
            r##"<a class="button" href="{url}" download><svg aria-hidden="true"><use href="#download"/></svg>Download file</a>"##
        )
        .unwrap();
    } else if !page.children.is_empty() {
        let url = link(page.base, "zip", page.relative);
        write!(
            body,
            r##"<a class="button" href="{url}" download><svg aria-hidden="true"><use href="#download"/></svg>Download ZIP</a>"##
        )
        .unwrap();
    }
    body.push_str("</div>");
    if folder {
        if page.can_write {
            write_toolbar(&mut body, &page);
        }
        listing(&mut body, &page);
    }
    body.push_str("</section>");
    body.push_str("<footer>The sender needs to stay online until your transfer finishes.</footer>");
    shell(title, &body)
}

fn render_file_preview(body: &mut String, page: &Page<'_>, icon: &str, escaped_name: &str) {
    let preview_url = link(page.base, "preview", page.relative);
    match preview_kind(&page.entry.name) {
        Some(PreviewKind::Image) if browser_image(&page.entry.name) => {
            write!(
                body,
                r#"<div class="preview-wrap"><div class="preview-stage"><img class="preview-img" src="{preview_url}" alt="{escaped_name}"></div></div>"#
            )
            .unwrap();
        }
        Some(PreviewKind::Video) => {
            write!(
                body,
                r#"<div class="preview-wrap"><div class="preview-stage"><video class="preview-video" controls preload="metadata" playsinline src="{preview_url}"></video></div></div>"#
            )
            .unwrap();
        }
        Some(PreviewKind::Audio) => {
            write!(
                body,
                r##"<svg class="hero" aria-hidden="true"><use href="#{icon}"/></svg><audio class="preview-audio" controls preload="metadata" src="{preview_url}"></audio>"##
            )
            .unwrap();
        }
        Some(PreviewKind::Pdf) => {
            write!(
                body,
                r#"<div class="preview-wrap"><div class="preview-stage"><iframe class="preview-pdf" src="{preview_url}" title="{escaped_name}"></iframe></div></div>"#
            )
            .unwrap();
        }
        Some(PreviewKind::Text) if page.text_preview.is_some() => {
            let (snippet, truncated) = page.text_preview.unwrap();
            write!(
                body,
                r#"<div class="preview-wrap"><div class="preview-text-box"><pre class="preview-text">{}</pre>"#,
                escape(snippet)
            )
            .unwrap();
            if truncated {
                body.push_str(
                    r#"<div class="preview-note">Showing first 64 KB — download for the full file.</div>"#,
                );
            }
            body.push_str("</div></div>");
        }
        _ => {
            write!(
                body,
                r##"<svg class="hero" aria-hidden="true"><use href="#{icon}"/></svg>"##
            )
            .unwrap();
        }
    }
}

fn write_toolbar(body: &mut String, page: &Page<'_>) {
    let upload_url = link(page.base, "upload", page.relative);
    let mkdir_url = link(page.base, "mkdir", page.relative);
    write!(
        body,
        r##"<div class="write-bar">
  <form class="inline-form" method="post" action="{upload_url}" enctype="multipart/form-data">
    <input class="file-input" type="file" name="file" multiple required aria-label="Choose files to upload">
    <button class="button secondary" type="submit"><svg aria-hidden="true"><use href="#upload"/></svg>Upload</button>
  </form>
  <details class="mkdir-details">
    <summary class="button secondary"><svg aria-hidden="true"><use href="#new-folder"/></svg>New folder</summary>
    <form class="inline-form" method="post" action="{mkdir_url}">
      <input class="text-input" type="text" name="name" placeholder="Folder name" maxlength="180" required>
      <button class="button secondary" type="submit">Create</button>
    </form>
  </details>
</div>"##
    )
    .unwrap();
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

fn listing(body: &mut String, page: &Page<'_>) {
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
    body.push_str(r#"<div class="columns grid" aria-hidden="true"><span>Name</span><span class="date">Modified</span><span>Size</span><span></span></div><ul>"#);
    let delete_url = link(page.base, "delete", page.relative);
    for entry in page.children[first..].iter().take(PAGE_SIZE) {
        let name = escape(&entry.name);
        let item_path = if page.relative.is_empty() {
            entry.name.clone()
        } else {
            format!("{}/{}", page.relative, entry.name)
        };
        let previewable = can_inline_preview(entry);
        let (row_url, row_download, row_label) = if entry.is_dir {
            (link(page.base, "", &item_path), "", "Open folder")
        } else if previewable {
            (link(page.base, "", &item_path), "", "Preview")
        } else {
            (
                link(page.base, "download", &item_path),
                " download",
                "Download",
            )
        };
        let icon_name = icon(entry);
        let bytes = if entry.is_dir {
            String::new()
        } else {
            size(entry.size)
        };
        let show_thumb = !entry.is_dir
            && browser_image(&entry.name)
            && entry.size > 0
            && entry.size <= MAX_THUMB_BYTES;

        body.push_str(r#"<li class="row-wrap">"#);
        write!(
            body,
            r#"<a class="row-link" href="{row_url}"{row_download}><span class="sr">{row_label} </span><span class="item">"#
        )
        .unwrap();
        if show_thumb {
            let thumb_url = link(page.base, "preview", &item_path);
            write!(
                body,
                r##"<span class="thumb-box"><svg aria-hidden="true"><use href="#{icon_name}"/></svg><img class="thumb-img" src="{thumb_url}" alt="" loading="lazy" decoding="async"></span>"##
            )
            .unwrap();
        } else {
            write!(
                body,
                r##"<svg aria-hidden="true"><use href="#{icon_name}"/></svg>"##
            )
            .unwrap();
        }
        write!(
            body,
            r#"<bdi>{name}</bdi></span><span class="date">{}</span><span>{bytes}</span></a><div class="row-actions">"#,
            modified(entry.modified)
        )
        .unwrap();
        if entry.is_dir {
            let open_url = link(page.base, "", &item_path);
            write!(
                body,
                r##"<a class="icon-btn" href="{open_url}" aria-label="Open {name}"><svg aria-hidden="true"><use href="#next"/></svg></a>"##
            )
            .unwrap();
        } else {
            let dl_url = link(page.base, "download", &item_path);
            write!(
                body,
                r##"<a class="icon-btn" href="{dl_url}" download aria-label="Download {name}" title="Download"><svg aria-hidden="true"><use href="#download"/></svg></a>"##
            )
            .unwrap();
        }
        if page.can_write {
            write!(
                body,
                r##"<form method="post" action="{delete_url}"><input type="hidden" name="item" value="{}"><button class="icon-btn danger" type="submit" aria-label="Delete {name}" title="Delete"><svg aria-hidden="true"><use href="#trash"/></svg></button></form>"##,
                escape(&item_path)
            )
            .unwrap();
        }
        body.push_str("</div></li>");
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
            '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}' => html.push('\u{fffd}'),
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
        "jpg" | "jpeg" | "heic" | "heif" | "gif" | "png" | "avif" | "webp" | "svg" | "bmp"
        | "ico" => "image",
        "mp4" | "m4v" | "mov" | "avi" | "webm" | "mkv" | "ogv" => "video",
        "wav" | "mp3" | "ogg" | "oga" | "m4a" | "flac" | "aac" => "audio",
        "7z" | "rar" | "zip" | "gz" | "tar" => "archive",
        "pdf" => "pdf",
        "doc" | "docx" | "txt" | "md" | "odt" | "rtf" | "json" | "csv" | "log" => "text",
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

    fn page<'a>(root: &'a Entry, children: &'a [Entry], can_write: bool) -> Page<'a> {
        Page {
            name: &root.name,
            base: "/s/example",
            relative: "",
            entry: root,
            children,
            page: 1,
            remaining: Duration::from_secs(3600),
            can_write,
            text_preview: None,
        }
    }

    #[test]
    fn directory_links_and_write_controls_respect_permissions() {
        let root = entry("Reports", true);
        let children = [
            entry("June", true),
            entry("review.pdf", false),
            entry("photo.png", false),
            entry("archive.bin", false),
        ];
        for can_write in [false, true] {
            let html = render(page(&root, &children, can_write));
            assert!(html.contains("/s/example/?path=June"));
            assert!(html.contains("/s/example/?path=review%2Epdf"));
            assert!(html.contains("/s/example/download?path=review%2Epdf"));
            assert!(html.contains("/s/example/preview?path=photo%2Epng"));
            assert!(html.contains("/s/example/download?path=archive%2Ebin"));
            assert!(html.contains("/s/example/zip?path="));
            assert_eq!(html.contains("/s/example/upload?path="), can_write);
            assert_eq!(html.contains("/s/example/mkdir?path="), can_write);
            assert_eq!(html.contains("/s/example/delete?path="), can_write);
            assert!(html.contains("01 Jan 1970"));
        }
    }

    #[test]
    fn names_are_html_safe_and_links_encode_full_paths_once() {
        let root = entry("July & August", true);
        let children = [entry("<script>+%23 ☀.txt", false)];
        let mut nested = page(&root, &children, false);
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
        assert_eq!(escape("photo\u{202e}exe"), "photo\u{fffd}exe");
    }

    #[test]
    fn root_file_renders_preview_or_fallback_icon() {
        let audio = entry("a+b.mp3", false);
        let html = render(page(&audio, &[], false));
        assert!(html.contains("a+b.mp3"));
        assert!(html.contains("<audio"));
        assert!(html.contains("/s/example/preview?path="));
        assert!(html.contains(r#"href="/s/example/download?path=""#));

        let image = entry("cat.jpg", false);
        let html = render(page(&image, &[], false));
        assert!(html.contains(r#"<img class="preview-img" src="/s/example/preview?path=""#));

        let text = entry("notes.txt", false);
        let mut p = page(&text, &[], false);
        p.text_preview = Some(("<hello>", true));
        let html = render(p);
        assert!(html.contains("&lt;hello&gt;"));
        assert!(html.contains("Showing first 64 KB"));

        let unknown = entry("backup.bin", false);
        let html = render(page(&unknown, &[], false));
        assert!(html.contains(r##"<use href="#file"/>"##));
        assert!(!html.contains("/preview?"));
    }

    #[test]
    fn long_folders_have_bounded_pages_and_stable_navigation() {
        let root = entry("Large folder", true);
        let children: Vec<_> = (0..=PAGE_SIZE)
            .map(|i| entry(&format!("File {i}"), false))
            .collect();
        let mut request = page(&root, &children, false);
        request.relative = "Large folder";
        request.page = 0;
        let first = render(request);
        assert_eq!(first.matches("<li ").count(), PAGE_SIZE);
        assert!(first.contains("Page 1 of 2"));
        assert!(first.contains("?path=Large%20folder&amp;page=2"));
        let mut request = page(&root, &children, false);
        request.page = usize::MAX;
        let last = render(request);
        assert_eq!(last.matches("<li ").count(), 1);
        assert!(last.contains("Page 2 of 2"));
        assert!(last.contains("?path=&amp;page=1"));
    }
}

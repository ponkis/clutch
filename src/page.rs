//! The recipient only needs a browser. All links work without scripts or remote assets.
use crate::{
    files::Entry,
    http::{PreviewKind, preview_kind},
    session::WebLocale,
};
use percent_encoding::{NON_ALPHANUMERIC, utf8_percent_encode};
use std::fmt::Write;
use std::time::{Duration, SystemTime};

pub struct Page<'a> {
    pub locale: &'a WebLocale,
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

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PinError {
    None,
    Invalid,
    Locked,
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

fn shell(locale: &WebLocale, title: &str, body: &str) -> String {
    let lang = escape(&locale.lang);
    let safe_title = escape(title);
    let direct = escape(locale.get("Web.DirectTransfer", "Direct transfer"));
    format!(
        r##"<!doctype html>
<html lang="{lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta name="robots" content="noindex,nofollow">
<title>{safe_title} · Clutch</title>
<style>{STYLE}</style>
</head>
<body>
{ICONS}
<header>
  <div class="brand"><svg aria-hidden="true"><use href="#logo"/></svg>Clutch</div>
  <span class="direct"><svg aria-hidden="true"><use href="#peers"/></svg>{direct}</span>
</header>
<main>{body}</main>
</body>
</html>"##
    )
}

pub fn unavailable(locale: &WebLocale) -> String {
    let title = locale.get("Web.ShareUnavailable", "Share unavailable");
    let heading = escape(title);
    let msg = escape(locale.get(
        "Web.ShareUnavailableBody",
        "This link may have expired or the item may have moved. Ask the sender for a new link.",
    ));
    let body = format!(
        r##"<section class="panel single">
<svg class="hero" aria-hidden="true"><use href="#unavailable"/></svg>
<h1>{heading}</h1>
<p>{msg}</p>
</section>"##
    );
    shell(locale, title, &body)
}

pub fn pin_gate(locale: &WebLocale, base: &str, next: &str, error: PinError) -> String {
    let title = locale.get("Web.PinTitle", "Enter PIN");
    let heading = escape(locale.get("Web.PinHeading", "PIN required"));
    let prompt = escape(locale.get(
        "Web.PinPrompt",
        "Enter the 8-digit PIN from the sender to open this share.",
    ));
    let placeholder = escape(locale.get("Web.PinPlaceholder", "8-digit PIN"));
    let label = escape(locale.get("Web.PinLabel", "8-digit PIN"));
    let submit = escape(locale.get("Web.PinSubmit", "Unlock"));
    let footer = escape(locale.get(
        "Web.FooterStayOnline",
        "The sender needs to stay online until your transfer finishes.",
    ));
    let action = format!("{}/unlock", escape(base));
    let escaped_next = escape(next);

    let err_html = match error {
        PinError::None => String::new(),
        PinError::Invalid => format!(
            r#"<div class="pin-error" role="alert">{}</div>"#,
            escape(locale.get(
                "Web.PinInvalid",
                "That PIN is incorrect. Check the 8-digit code and try again.",
            ))
        ),
        PinError::Locked => format!(
            r#"<div class="pin-error" role="alert">{}</div>"#,
            escape(locale.get(
                "Web.PinLocked",
                "Too many incorrect attempts. Wait a moment and try again.",
            ))
        ),
    };

    let body = format!(
        r##"<section class="panel single">
<svg class="hero" aria-hidden="true"><use href="#lock"/></svg>
<h1>{heading}</h1>
<p>{prompt}</p>
{err_html}
<form class="pin-form" method="post" action="{action}">
  <input type="hidden" name="next" value="{escaped_next}">
  <input class="pin-input" type="text" name="pin" inputmode="numeric" autocomplete="one-time-code" pattern="[0-9\s\-]{{8,12}}" minlength="8" maxlength="12" placeholder="{placeholder}" aria-label="{label}" autofocus required>
  <button class="button" type="submit">{submit}</button>
</form>
</section>
<footer>{footer}</footer>"##
    );
    shell(locale, title, &body)
}

pub fn render(page: Page<'_>) -> String {
    let locale = page.locale;
    let folder = page.entry.is_dir;
    let name = if page.relative.is_empty() {
        page.name
    } else {
        &page.entry.name
    };
    let (layout, title, detail) = if folder {
        let count = page.children.len();
        let items = if count == 1 {
            escape(locale.get("Web.ItemOne", "1 item"))
        } else {
            escape(&locale.format1("Web.ItemMany", "{0} items", &count.to_string()))
        };
        (
            "directory",
            locale.get("Web.SharedFolder", "Shared folder"),
            items,
        )
    } else {
        (
            "single",
            locale.get("Web.SharedFile", "Shared file"),
            size(page.entry.size),
        )
    };
    let mut body = format!(r#"<section class="panel {layout}">"#);
    breadcrumbs(&mut body, &page);
    let icon = icon(page.entry);
    let escaped_name = escape(name);
    let expires = escape(&expires(locale, page.remaining));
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
        format!(
            r#"<span aria-hidden="true">·</span><span class="badge">{}</span>"#,
            escape(locale.get("Web.ReadWrite", "Read & write"))
        )
    } else {
        String::new()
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
        let dl_file = escape(locale.get("Web.DownloadFile", "Download file"));
        write!(
            body,
            r##"<a class="button" href="{url}" download><svg aria-hidden="true"><use href="#download"/></svg>{dl_file}</a>"##
        )
        .unwrap();
    } else if !page.children.is_empty() {
        let url = link(page.base, "zip", page.relative);
        let dl_zip = escape(locale.get("Web.DownloadZip", "Download ZIP"));
        write!(
            body,
            r##"<a class="button" href="{url}" download><svg aria-hidden="true"><use href="#download"/></svg>{dl_zip}</a>"##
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
    write!(
        body,
        "<footer>{}</footer>",
        escape(locale.get(
            "Web.FooterStayOnline",
            "The sender needs to stay online until your transfer finishes."
        ))
    )
    .unwrap();
    shell(locale, title, &body)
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
                write!(
                    body,
                    r#"<div class="preview-note">{}</div>"#,
                    escape(page.locale.get(
                        "Web.PreviewTruncated",
                        "Showing first 64 KB — download for the full file."
                    ))
                )
                .unwrap();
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
    let locale = page.locale;
    let upload_url = link(page.base, "upload", page.relative);
    let mkdir_url = link(page.base, "mkdir", page.relative);
    let choose_files = escape(locale.get("Web.ChooseFilesUpload", "Choose files to upload"));
    let upload = escape(locale.get("Web.Upload", "Upload"));
    let new_folder = escape(locale.get("Web.NewFolder", "New folder"));
    let folder_name = escape(locale.get("Web.FolderName", "Folder name"));
    let create = escape(locale.get("Web.Create", "Create"));
    write!(
        body,
        r##"<div class="write-bar">
  <form class="inline-form" method="post" action="{upload_url}" enctype="multipart/form-data">
    <input class="file-input" type="file" name="file" multiple required aria-label="{choose_files}">
    <button class="button secondary" type="submit"><svg aria-hidden="true"><use href="#upload"/></svg>{upload}</button>
  </form>
  <details class="mkdir-details">
    <summary class="button secondary"><svg aria-hidden="true"><use href="#new-folder"/></svg>{new_folder}</summary>
    <form class="inline-form" method="post" action="{mkdir_url}">
      <input class="text-input" type="text" name="name" placeholder="{folder_name}" minlength="1" maxlength="180" pattern="[^&lt;&gt;:&quot;/\\|?*]+" required>
      <button class="button secondary" type="submit">{create}</button>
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
    let parents_label = escape(page.locale.get("Web.ParentFolders", "Parent folders"));
    write!(
        body,
        r#"<nav class="parents" aria-label="{parents_label}">"#
    )
    .unwrap();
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
    let locale = page.locale;
    if page.children.is_empty() {
        write!(
            body,
            r#"<p class="empty">{}</p>"#,
            escape(locale.get("Web.FolderEmpty", "This folder is empty."))
        )
        .unwrap();
        return;
    }
    let total = page.children.len().div_ceil(PAGE_SIZE);
    let current = page.page.clamp(1, total);
    let first = (current - 1) * PAGE_SIZE;
    if total > 1 {
        pager(body, page, current, total);
    }
    let col_name = escape(locale.get("Web.ColName", "Name"));
    let col_mod = escape(locale.get("Web.ColModified", "Modified"));
    let col_size = escape(locale.get("Web.ColSize", "Size"));
    write!(
        body,
        r#"<div class="columns grid" aria-hidden="true"><span>{col_name}</span><span class="date">{col_mod}</span><span>{col_size}</span><span></span></div><ul>"#
    )
    .unwrap();
    let open_folder_lbl = escape(locale.get("Web.OpenFolder", "Open folder"));
    let preview_lbl = escape(locale.get("Web.Preview", "Preview"));
    let download_lbl = escape(locale.get("Web.Download", "Download"));
    let delete_lbl = escape(locale.get("Web.Delete", "Delete"));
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
            (
                link(page.base, "", &item_path),
                "",
                open_folder_lbl.as_str(),
            )
        } else if previewable {
            (link(page.base, "", &item_path), "", preview_lbl.as_str())
        } else {
            (
                link(page.base, "download", &item_path),
                " download",
                download_lbl.as_str(),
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
            let open_aria = escape(&locale.format1("Web.OpenItem", "Open {0}", &entry.name));
            write!(
                body,
                r##"<a class="icon-btn" href="{open_url}" aria-label="{open_aria}"><svg aria-hidden="true"><use href="#next"/></svg></a>"##
            )
            .unwrap();
        } else {
            let dl_url = link(page.base, "download", &item_path);
            let dl_aria = escape(&locale.format1("Web.DownloadItem", "Download {0}", &entry.name));
            write!(
                body,
                r##"<a class="icon-btn" href="{dl_url}" download aria-label="{dl_aria}" title="{download_lbl}"><svg aria-hidden="true"><use href="#download"/></svg></a>"##
            )
            .unwrap();
        }
        if page.can_write {
            let del_aria = escape(&locale.format1("Web.DeleteItem", "Delete {0}", &entry.name));
            write!(
                body,
                r##"<form method="post" action="{delete_url}"><input type="hidden" name="item" value="{}"><button class="icon-btn danger" type="submit" aria-label="{del_aria}" title="{delete_lbl}"><svg aria-hidden="true"><use href="#trash"/></svg></button></form>"##,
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
    let locale = page.locale;
    let folder = link(page.base, "", page.relative);
    let pages_aria = escape(locale.get("Web.FolderPages", "Folder pages"));
    let prev_lbl = escape(locale.get("Web.Previous", "Previous"));
    let next_lbl = escape(locale.get("Web.Next", "Next"));
    let page_of = escape(&locale.format2(
        "Web.PageOf",
        "Page {0} of {1}",
        &current.to_string(),
        &total.to_string(),
    ));
    write!(body, r#"<nav class="pager" aria-label="{pages_aria}">"#).unwrap();
    if current > 1 {
        write!(
            body,
            r#"<a rel="prev" href="{folder}&amp;page={}">{prev_lbl}</a>"#,
            current - 1
        )
        .unwrap();
    }
    write!(body, "<span>{page_of}</span>").unwrap();
    if current < total {
        write!(
            body,
            r#"<a rel="next" href="{folder}&amp;page={}">{next_lbl}</a>"#,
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

fn expires(locale: &WebLocale, remaining: Duration) -> String {
    let minutes = remaining.as_secs().div_ceil(60);
    match minutes {
        0 => locale.get("Web.Expired", "Expired").to_owned(),
        1 if remaining.as_secs() < 60 => locale
            .get("Web.ExpiresUnderMinute", "Expires in under a minute")
            .to_owned(),
        1..60 => locale.format1(
            "Web.ExpiresMinutes",
            "Expires in {0} min",
            &minutes.to_string(),
        ),
        60..1440 => {
            let h = minutes / 60;
            let m = minutes % 60;
            if m == 0 {
                locale.format1("Web.ExpiresHours", "Expires in {0}h", &h.to_string())
            } else {
                locale.format2(
                    "Web.ExpiresHoursMinutes",
                    "Expires in {0}h {1}m",
                    &h.to_string(),
                    &m.to_string(),
                )
            }
        }
        _ => {
            let d = minutes / 1440;
            let h = (minutes % 1440) / 60;
            if h == 0 {
                locale.format1("Web.ExpiresDays", "Expires in {0}d", &d.to_string())
            } else {
                locale.format2(
                    "Web.ExpiresDaysHours",
                    "Expires in {0}d {1}h",
                    &d.to_string(),
                    &h.to_string(),
                )
            }
        }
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
    use std::collections::HashMap;

    fn entry(name: &str, is_dir: bool) -> Entry {
        Entry {
            name: name.to_owned(),
            is_dir,
            size: 1234,
            modified: Some(SystemTime::UNIX_EPOCH),
        }
    }

    fn page<'a>(
        locale: &'a WebLocale,
        root: &'a Entry,
        children: &'a [Entry],
        can_write: bool,
    ) -> Page<'a> {
        Page {
            locale,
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
        let locale = WebLocale::default();
        let root = entry("Reports", true);
        let children = [
            entry("June", true),
            entry("review.pdf", false),
            entry("photo.png", false),
            entry("archive.bin", false),
        ];
        for can_write in [false, true] {
            let html = render(page(&locale, &root, &children, can_write));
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
        let locale = WebLocale::default();
        let root = entry("July & August", true);
        let children = [entry("<script>+%23 ☀.txt", false)];
        let mut nested = page(&locale, &root, &children, false);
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
        let locale = WebLocale::default();
        let audio = entry("a+b.mp3", false);
        let html = render(page(&locale, &audio, &[], false));
        assert!(html.contains("a+b.mp3"));
        assert!(html.contains("<audio"));
        assert!(html.contains("/s/example/preview?path="));
        assert!(html.contains(r#"href="/s/example/download?path=""#));

        let image = entry("cat.jpg", false);
        let html = render(page(&locale, &image, &[], false));
        assert!(html.contains(r#"<img class="preview-img" src="/s/example/preview?path=""#));

        let text = entry("notes.txt", false);
        let mut p = page(&locale, &text, &[], false);
        p.text_preview = Some(("<hello>", true));
        let html = render(p);
        assert!(html.contains("&lt;hello&gt;"));
        assert!(html.contains("Showing first 64 KB"));

        let unknown = entry("backup.bin", false);
        let html = render(page(&locale, &unknown, &[], false));
        assert!(html.contains(r##"<use href="#file"/>"##));
        assert!(!html.contains("/preview?"));
    }

    #[test]
    fn long_folders_have_bounded_pages_and_stable_navigation() {
        let locale = WebLocale::default();
        let root = entry("Large folder", true);
        let children: Vec<_> = (0..=PAGE_SIZE)
            .map(|i| entry(&format!("File {i}"), false))
            .collect();
        let mut request = page(&locale, &root, &children, false);
        request.relative = "Large folder";
        request.page = 0;
        let first = render(request);
        assert_eq!(first.matches("<li ").count(), PAGE_SIZE);
        assert!(first.contains("Page 1 of 2"));
        assert!(first.contains("?path=Large%20folder&amp;page=2"));
        let mut request = page(&locale, &root, &children, false);
        request.page = usize::MAX;
        let last = render(request);
        assert_eq!(last.matches("<li ").count(), 1);
        assert!(last.contains("Page 2 of 2"));
        assert!(last.contains("?path=&amp;page=1"));
    }

    #[test]
    fn pin_gate_and_localized_strings_escape_html() {
        let mut strings = HashMap::new();
        strings.insert(
            "Web.PinHeading".to_owned(),
            "PIN requerido <safe>".to_owned(),
        );
        strings.insert("Web.PinSubmit".to_owned(), "Desbloquear".to_owned());
        let locale = WebLocale::new("es".to_owned(), strings);
        let html = pin_gate(&locale, "/s/abc", "/s/abc/?path=Docs", PinError::Invalid);
        assert!(html.contains(r#"<html lang="es">"#));
        assert!(html.contains("PIN requerido &lt;safe&gt;"));
        assert!(html.contains("Desbloquear"));
        assert!(html.contains(r#"action="/s/abc/unlock""#));
        assert!(html.contains(r#"value="/s/abc/?path=Docs""#));
        assert!(html.contains(r#"role="alert""#));
    }
}

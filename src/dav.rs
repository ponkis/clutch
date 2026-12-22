//! WebDAV implementation supporting Read and ReadWrite scopes at `/` or `/dav/`.
//! Discovery echoes the exact request URI path for the root collection so strict
//! clients never misinterpret the root as a child folder.

use crate::{
    Share,
    files::{Entry, Scope},
    http::{ServeMode, etag, http_modified, mime_type, serve_file, stream_to_file},
    session::secret,
};
use axum::{
    body::Body,
    http::{HeaderMap, Method, StatusCode, header},
    response::{IntoResponse, Response},
};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC, percent_decode_str, utf8_percent_encode};
use std::{
    fmt::Write,
    io,
    sync::Arc,
    time::{SystemTime, UNIX_EPOCH},
};
use tokio::fs::File;

const ALLOW_READ: &str = "OPTIONS, PROPFIND, GET, HEAD";
const ALLOW_WRITE: &str =
    "OPTIONS, PROPFIND, GET, HEAD, PUT, DELETE, MKCOL, MOVE, COPY, LOCK, UNLOCK, PROPPATCH";
const XML: [(&str, &str); 1] = [("content-type", "application/xml; charset=utf-8")];
const MAX_XML_BYTES: usize = 8 * 1024 * 1024;
const PATH: &AsciiSet = &NON_ALPHANUMERIC
    .remove(b'/')
    .remove(b'-')
    .remove(b'_')
    .remove(b'.')
    .remove(b'~');

#[derive(Clone, Copy)]
enum Depth {
    Zero,
    One,
    OneNoRoot,
}

pub async fn respond(
    share: Arc<Share>,
    method: Method,
    headers: HeaderMap,
    relative: String,
    base: String,
    req_path: String,
    body: Body,
) -> Response {
    let can_write = share.access.can_write() && !share.scope.is_bundle();
    let allow = if can_write { ALLOW_WRITE } else { ALLOW_READ };
    let dav_level = if can_write { "1, 2" } else { "1" };

    match method.as_str() {
        "OPTIONS" => (
            StatusCode::OK,
            [
                ("allow", allow),
                ("dav", dav_level),
                ("ms-author-via", "DAV"),
            ],
        )
            .into_response(),
        "HEAD" | "GET" => {
            let check = share.clone();
            let rel_check = relative.clone();
            let entry = tokio::task::spawn_blocking(move || check.scope.entry(&rel_check)).await;
            if let Ok(Ok(entry)) = entry
                && entry.is_dir
            {
                let mut builder = Response::builder()
                    .status(StatusCode::OK)
                    .header(header::ETAG, etag(0, entry.modified))
                    .header(header::CONTENT_LENGTH, 0);
                if let Some(lm) = http_modified(entry.modified) {
                    builder = builder.header(header::LAST_MODIFIED, lm);
                }
                return builder.body(Body::empty()).unwrap();
            }
            serve_file(share, relative, method, headers, ServeMode::Dav).await
        }
        "PROPFIND" => {
            let depth = match headers
                .get("depth")
                .and_then(|h| h.to_str().ok())
                .map(|s| s.trim().to_ascii_lowercase())
                .as_deref()
            {
                Some("0") => Depth::Zero,
                Some("1") | None => Depth::One,
                Some("1,noroot") => Depth::OneNoRoot,
                Some("infinity") => {
                    return (
                        StatusCode::FORBIDDEN,
                        XML,
                        r#"<D:error xmlns:D="DAV:"><D:propfind-finite-depth/></D:error>"#,
                    )
                        .into_response();
                }
                _ => return StatusCode::BAD_REQUEST.into_response(),
            };
            let listing = share.clone();
            let result = tokio::task::spawn_blocking(move || {
                properties(
                    &listing.scope,
                    &base,
                    &req_path,
                    &relative,
                    depth,
                    can_write,
                )
            })
            .await;
            if !share.active() {
                return StatusCode::NOT_FOUND.into_response();
            }
            match result {
                Ok(Ok(xml)) => (StatusCode::MULTI_STATUS, XML, xml).into_response(),
                Ok(Err(status)) => status.into_response(),
                Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
            }
        }
        "PUT" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            if relative.is_empty() {
                return StatusCode::METHOD_NOT_ALLOWED.into_response();
            }
            let writer = share.clone();
            let rel = relative.clone();
            let opened = tokio::task::spawn_blocking(move || writer.scope.write_file(&rel)).await;
            let (std_file, existed) = match opened {
                Ok(Ok(pair)) => pair,
                Ok(Err(err)) if err.kind() == io::ErrorKind::NotFound => {
                    return StatusCode::CONFLICT.into_response();
                }
                Ok(Err(_)) => return StatusCode::FORBIDDEN.into_response(),
                Err(_) => return StatusCode::INTERNAL_SERVER_ERROR.into_response(),
            };
            if let Err(status) = stream_to_file(&share, body, File::from_std(std_file)).await {
                return status.into_response();
            }
            if existed {
                StatusCode::NO_CONTENT.into_response()
            } else {
                StatusCode::CREATED.into_response()
            }
        }
        "MKCOL" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            if headers
                .get(header::CONTENT_LENGTH)
                .and_then(|v| v.to_str().ok())
                .and_then(|s| s.parse::<u64>().ok())
                .is_some_and(|len| len > 0)
            {
                return StatusCode::UNSUPPORTED_MEDIA_TYPE.into_response();
            }
            let target = share.clone();
            let result =
                tokio::task::spawn_blocking(move || target.scope.create_dir(&relative)).await;
            match result {
                Ok(Ok(())) => StatusCode::CREATED.into_response(),
                Ok(Err(e)) if e.kind() == io::ErrorKind::AlreadyExists => {
                    StatusCode::METHOD_NOT_ALLOWED.into_response()
                }
                Ok(Err(e)) if e.kind() == io::ErrorKind::NotFound => {
                    StatusCode::CONFLICT.into_response()
                }
                Ok(Err(_)) => StatusCode::FORBIDDEN.into_response(),
                Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
            }
        }
        "DELETE" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            if relative.is_empty() {
                return StatusCode::FORBIDDEN.into_response();
            }
            let target = share.clone();
            let result = tokio::task::spawn_blocking(move || target.scope.remove(&relative)).await;
            match result {
                Ok(Ok(())) => StatusCode::NO_CONTENT.into_response(),
                Ok(Err(e)) if e.kind() == io::ErrorKind::NotFound => {
                    StatusCode::NOT_FOUND.into_response()
                }
                Ok(Err(_)) => StatusCode::FORBIDDEN.into_response(),
                Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
            }
        }
        "MOVE" | "COPY" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            let Some(dest_rel) = parse_destination(&headers, &share, &base) else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            let overwrite = headers
                .get("overwrite")
                .and_then(|v| v.to_str().ok())
                .is_none_or(|v| !v.trim().eq_ignore_ascii_case("F"));
            let is_move = method.as_str() == "MOVE";
            let target = share.clone();
            let result = tokio::task::spawn_blocking(move || {
                if is_move {
                    target.scope.rename(&relative, &dest_rel, overwrite)
                } else {
                    target.scope.copy_item(&relative, &dest_rel, overwrite)
                }
            })
            .await;
            match result {
                Ok(Ok(true)) => StatusCode::NO_CONTENT.into_response(),
                Ok(Ok(false)) => StatusCode::CREATED.into_response(),
                Ok(Err(e)) if e.kind() == io::ErrorKind::AlreadyExists => {
                    StatusCode::PRECONDITION_FAILED.into_response()
                }
                Ok(Err(e)) if e.kind() == io::ErrorKind::NotFound => {
                    StatusCode::CONFLICT.into_response()
                }
                Ok(Err(_)) => StatusCode::FORBIDDEN.into_response(),
                Err(_) => StatusCode::INTERNAL_SERVER_ERROR.into_response(),
            }
        }
        "LOCK" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            let token = format!(
                "opaquelocktoken:{}",
                secret::<16>().unwrap_or_else(|_| "clutch-lock".to_owned())
            );
            let href = encode_href(&base, &relative, false);
            let mut xml = String::from(
                r#"<?xml version="1.0" encoding="utf-8"?><D:prop xmlns:D="DAV:"><D:lockdiscovery><D:activelock><D:locktype><D:write/></D:locktype><D:lockscope><D:exclusive/></D:lockscope><D:depth>0</D:depth><D:timeout>Second-600</D:timeout><D:locktoken><D:href>"#,
            );
            push_text(&mut xml, &token);
            xml.push_str("</D:href></D:locktoken><D:lockroot><D:href>");
            push_text(&mut xml, &href);
            xml.push_str("</D:href></D:lockroot></D:activelock></D:lockdiscovery></D:prop>");
            Response::builder()
                .status(StatusCode::OK)
                .header(header::CONTENT_TYPE, "application/xml; charset=utf-8")
                .header("lock-token", format!("<{token}>"))
                .body(Body::from(xml))
                .unwrap()
        }
        "UNLOCK" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            StatusCode::NO_CONTENT.into_response()
        }
        "PROPPATCH" => {
            if !can_write {
                return (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response();
            }
            let href = encode_href(&base, &relative, false);
            let mut xml = String::from(
                r#"<?xml version="1.0" encoding="utf-8"?><D:multistatus xmlns:D="DAV:"><D:response><D:href>"#,
            );
            push_text(&mut xml, &href);
            xml.push_str(
                "</D:href><D:propstat><D:prop/><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response></D:multistatus>",
            );
            (StatusCode::MULTI_STATUS, XML, xml).into_response()
        }
        _ => (StatusCode::METHOD_NOT_ALLOWED, [("allow", allow)]).into_response(),
    }
}

fn parse_destination(headers: &HeaderMap, share: &Share, base: &str) -> Option<String> {
    let raw = headers.get("destination")?.to_str().ok()?.trim();
    let path = if let Some(rest) = raw
        .strip_prefix("http://")
        .or_else(|| raw.strip_prefix("https://"))
    {
        let (host, path) = rest.split_once('/')?;
        if host != share.addr.to_string() {
            return None;
        }
        format!("/{path}")
    } else if raw.starts_with('/') {
        raw.to_owned()
    } else {
        return None;
    };
    let path = path.split('?').next().unwrap_or(&path);
    let prefix = if base.is_empty() {
        "/".to_owned()
    } else {
        format!("{base}/")
    };
    let tail = path.strip_prefix(&prefix)?;
    let trimmed = tail.strip_suffix('/').unwrap_or(tail);
    let decoded = percent_decode_str(trimmed).decode_utf8().ok()?;
    if decoded.is_empty() {
        return None;
    }
    Some(decoded.into_owned())
}

fn encode_href(base: &str, relative: &str, is_dir: bool) -> String {
    let mut href = if relative.is_empty() {
        if base.is_empty() {
            "/".to_owned()
        } else {
            format!("{base}/")
        }
    } else if base.is_empty() {
        format!("/{}", utf8_percent_encode(relative, PATH))
    } else {
        format!("{}/{}", base, utf8_percent_encode(relative, PATH))
    };
    if is_dir && !href.ends_with('/') {
        href.push('/');
    }
    href
}

fn properties(
    scope: &Scope,
    base: &str,
    req_path: &str,
    relative: &str,
    depth: Depth,
    can_write: bool,
) -> Result<String, StatusCode> {
    let entry = scope.entry(relative).map_err(|_| StatusCode::NOT_FOUND)?;
    let mut xml =
        String::from(r#"<?xml version="1.0" encoding="utf-8"?><D:multistatus xmlns:D="DAV:">"#);
    let canonical = encode_href(base, relative, entry.is_dir);
    // Echo the exact request URI path for the target collection so strict clients
    // always recognize it as self rather than a child folder.
    let self_href = if relative.is_empty() && !req_path.is_empty() {
        req_path.to_owned()
    } else {
        canonical.clone()
    };
    if !matches!(depth, Depth::OneNoRoot) {
        append_response(&mut xml, &self_href, &entry, can_write);
    }
    if entry.is_dir && matches!(depth, Depth::One | Depth::OneNoRoot) {
        let mut href = canonical;
        let prefix = href.len();
        for child in scope.list(relative).map_err(|_| StatusCode::FORBIDDEN)? {
            href.truncate(prefix);
            href.extend(utf8_percent_encode(&child.name, PATH));
            if child.is_dir {
                href.push('/');
            }
            append_response(&mut xml, &href, &child, can_write);
            if xml.len() > MAX_XML_BYTES {
                return Err(StatusCode::INSUFFICIENT_STORAGE);
            }
        }
    }
    xml.push_str("</D:multistatus>");
    Ok(xml)
}

fn iso8601_utc(time: SystemTime) -> Option<String> {
    let secs = time.duration_since(UNIX_EPOCH).ok()?.as_secs();
    if secs >= 253_402_300_800 {
        return None;
    }
    let days = (secs / 86_400) as i64;
    let rem = secs % 86_400;
    let hour = rem / 3600;
    let min = (rem % 3600) / 60;
    let sec = rem % 60;
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146_096) / 365;
    let y = yoe as i64 + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = y + i64::from(m <= 2);
    Some(format!(
        "{year:04}-{m:02}-{d:02}T{hour:02}:{min:02}:{sec:02}Z"
    ))
}

fn append_response(xml: &mut String, href: &str, entry: &Entry, can_write: bool) {
    xml.push_str("<D:response><D:href>");
    push_text(xml, href);
    xml.push_str("</D:href><D:propstat><D:prop><D:displayname>");
    push_text(xml, &entry.name);
    xml.push_str("</D:displayname>");
    if entry.is_dir {
        xml.push_str("<D:resourcetype><D:collection/></D:resourcetype>");
    } else {
        write!(
            xml,
            "<D:resourcetype/><D:getcontenttype>{}</D:getcontenttype><D:getcontentlength>{}</D:getcontentlength>",
            mime_type(&entry.name),
            entry.size
        )
        .unwrap();
    }
    write!(
        xml,
        "<D:getetag>{}</D:getetag>",
        etag(if entry.is_dir { 0 } else { entry.size }, entry.modified)
    )
    .unwrap();
    // NTFS dates can lie outside httpdate's supported range (1970..=9999).
    if let Some(time) = entry.modified
        && time
            .duration_since(UNIX_EPOCH)
            .is_ok_and(|d| d.as_secs() < 253_402_300_800)
    {
        write!(
            xml,
            "<D:getlastmodified>{}</D:getlastmodified>",
            httpdate::fmt_http_date(time)
        )
        .unwrap();
        if let Some(iso) = iso8601_utc(time) {
            write!(xml, "<D:creationdate>{iso}</D:creationdate>").unwrap();
        }
    }
    if can_write {
        xml.push_str(
            "<D:supportedlock><D:lockentry><D:lockscope><D:exclusive/></D:lockscope><D:locktype><D:write/></D:locktype></D:lockentry></D:supportedlock>",
        );
    }
    xml.push_str("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
}

fn push_text(xml: &mut String, text: &str) {
    for c in text.chars() {
        match c {
            '&' => xml.push_str("&amp;"),
            '<' => xml.push_str("&lt;"),
            '>' => xml.push_str("&gt;"),
            '\t' | '\n' | '\r' => xml.push(c),
            '\0'..='\x1f' | '\u{fffe}' | '\u{ffff}' => xml.push('\u{fffd}'),
            _ => xml.push(c),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{fs, time::Duration};

    #[test]
    fn depth_and_escaping() {
        let root = tempfile::TempDir::with_prefix("clutch").unwrap();
        let folder = root.path().join("Drafts & files");
        fs::create_dir(&folder).unwrap();
        fs::write(folder.join("à+# 50%.txt"), b"sample").unwrap();
        let scope = Scope::open(root.path()).unwrap();

        let shallow = properties(&scope, "", "/", "", Depth::Zero, false).unwrap();
        assert_eq!(shallow.matches("<D:response>").count(), 1);
        assert!(shallow.contains("<D:href>/</D:href>"));
        let top = properties(&scope, "", "/", "", Depth::One, false).unwrap();
        assert_eq!(top.matches("<D:response>").count(), 2);
        assert!(top.contains("<D:href>/Drafts%20%26%20files/</D:href>"));
        assert!(top.contains("<D:displayname>Drafts &amp; files</D:displayname>"));
        assert!(!top.contains("50%.txt"));
        let noroot = properties(&scope, "/dav", "/dav", "", Depth::OneNoRoot, false).unwrap();
        assert_eq!(noroot.matches("<D:response>").count(), 1);
        let nested = properties(
            &scope,
            "/dav",
            "/dav/Drafts%20%26%20files/",
            "Drafts & files",
            Depth::One,
            true,
        )
        .unwrap();
        assert_eq!(nested.matches("<D:collection/>").count(), 1);
        assert!(nested.contains("<D:supportedlock>"));
        assert!(nested.contains("/dav/Drafts%20%26%20files/%C3%A0%2B%23%2050%25.txt</D:href>"));
        assert!(nested.contains("<D:getcontentlength>6</D:getcontentlength>"));
        assert!(!nested.contains(root.path().to_str().unwrap()));
        assert_eq!(
            properties(&scope, "", "/", "..", Depth::One, false),
            Err(StatusCode::NOT_FOUND)
        );
    }

    #[test]
    fn unusual_names_and_dates_do_not_break_xml() {
        let mut xml = String::new();
        let mut entry = Entry {
            name: "x</D:displayname>&\u{1f}\u{ffff}".into(),
            size: 0,
            is_dir: false,
            modified: Some(UNIX_EPOCH - Duration::from_secs(1)),
        };
        append_response(&mut xml, "/x", &entry, false);
        assert!(xml.contains("x&lt;/D:displayname&gt;&amp;\u{fffd}\u{fffd}"));
        assert!(!xml.contains("getlastmodified"));
        entry.modified = Some(UNIX_EPOCH);
        append_response(&mut xml, "/x", &entry, false);
        assert!(xml.contains("Thu, 01 Jan 1970 00:00:00 GMT"));
        assert!(xml.contains("<D:creationdate>1970-01-01T00:00:00Z</D:creationdate>"));
    }
}

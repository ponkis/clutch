//! Read-only WebDAV subset for clients that can use a direct folder URL.
//! Discovery always returns the same small set of live properties (allprop).
//! Never parse client XML or expose paths outside the authenticated share.

use crate::{
    Share,
    files::{Entry, Scope},
    http::download,
};
use axum::{
    http::{HeaderMap, Method, StatusCode},
    response::{IntoResponse, Response},
};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC, utf8_percent_encode};
use std::{fmt::Write, sync::Arc, time::UNIX_EPOCH};

const ALLOW: &str = "OPTIONS, PROPFIND, GET, HEAD";
const XML: [(&str, &str); 1] = [("content-type", "application/xml; charset=utf-8")];
// Each href repeats its parent path. Bound the encoded result as well as the
// number of entries already limited by Scope::list.
const MAX_XML_BYTES: usize = 8 * 1024 * 1024;
const PATH: &AsciiSet = &NON_ALPHANUMERIC
    .remove(b'/')
    .remove(b'-')
    .remove(b'_')
    .remove(b'.')
    .remove(b'~');

pub async fn respond(
    share: Arc<Share>,
    method: Method,
    headers: HeaderMap,
    relative: String,
    base: String,
) -> Response {
    match method.as_str() {
        "OPTIONS" => [("allow", ALLOW), ("dav", "1"), ("ms-author-via", "DAV")].into_response(),
        "HEAD" | "GET" => download(share, relative, method, headers).await,
        "PROPFIND" => {
            let children = match headers.get("depth").map(|h| h.as_bytes()) {
                Some(b"0") => false,
                Some(b"1") => true,
                // Per RFC 4918 §9.1 an omitted Depth means infinity.
                None | Some(b"infinity") => {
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
                properties(&listing.scope, &base, &relative, children)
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
        _ => (StatusCode::METHOD_NOT_ALLOWED, [("allow", ALLOW)]).into_response(),
    }
}

fn properties(
    scope: &Scope,
    base: &str,
    relative: &str,
    children: bool,
) -> Result<String, StatusCode> {
    let entry = scope.entry(relative).map_err(|_| StatusCode::NOT_FOUND)?;
    let mut xml =
        String::from(r#"<?xml version="1.0" encoding="utf-8"?><D:multistatus xmlns:D="DAV:">"#);
    let mut href = format!("{}/{}", base, utf8_percent_encode(relative, PATH));
    if entry.is_dir && !href.ends_with('/') {
        href.push('/');
    }
    append_response(&mut xml, &href, &entry);
    if entry.is_dir && children {
        // Reuse the encoded directory prefix for every child.
        let prefix = href.len();
        for child in scope.list(relative).map_err(|_| StatusCode::FORBIDDEN)? {
            href.truncate(prefix);
            href.extend(utf8_percent_encode(&child.name, PATH));
            if child.is_dir {
                href.push('/');
            }
            append_response(&mut xml, &href, &child);
            if xml.len() > MAX_XML_BYTES {
                return Err(StatusCode::INSUFFICIENT_STORAGE);
            }
        }
    }
    xml.push_str("</D:multistatus>");
    Ok(xml)
}

fn append_response(xml: &mut String, href: &str, entry: &Entry) {
    xml.push_str("<D:response><D:href>");
    push_text(xml, href);
    xml.push_str("</D:href><D:propstat><D:prop><D:displayname>");
    push_text(xml, &entry.name);
    xml.push_str("</D:displayname>");
    if entry.is_dir {
        xml.push_str("<D:resourcetype><D:collection/></D:resourcetype>");
    } else {
        xml.push_str(
            "<D:resourcetype/><D:getcontenttype>application/octet-stream</D:getcontenttype>",
        );
        write!(
            xml,
            "<D:getcontentlength>{}</D:getcontentlength>",
            entry.size
        )
        .unwrap();
    }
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

        let shallow = properties(&scope, "/dav/test", "", false).unwrap();
        assert_eq!(shallow.matches("<D:response>").count(), 1);
        assert!(shallow.contains("<D:href>/dav/test/</D:href>"));
        let top = properties(&scope, "/dav/test", "", true).unwrap();
        assert_eq!(top.matches("<D:response>").count(), 2);
        assert!(top.contains("<D:href>/dav/test/Drafts%20%26%20files/</D:href>"));
        assert!(top.contains("<D:displayname>Drafts &amp; files</D:displayname>"));
        assert!(!top.contains("50%.txt"));
        let nested = properties(&scope, "/dav/test", "Drafts & files", true).unwrap();
        assert_eq!(nested.matches("<D:collection/>").count(), 1);
        assert!(
            nested.contains("/dav/test/Drafts%20%26%20files/%C3%A0%2B%23%2050%25.txt</D:href>")
        );
        assert!(nested.contains("<D:getcontentlength>6</D:getcontentlength>"));
        assert!(!nested.contains(root.path().to_str().unwrap()));
        assert_eq!(
            properties(&scope, "/dav/test", "..", true),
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
        append_response(&mut xml, "/dav/test/x", &entry);
        assert!(xml.contains("x&lt;/D:displayname&gt;&amp;\u{fffd}\u{fffd}"));
        assert!(!xml.contains("getlastmodified"));
        entry.modified = Some(UNIX_EPOCH);
        append_response(&mut xml, "/dav/test/x", &entry);
        assert!(xml.contains("Thu, 01 Jan 1970 00:00:00 GMT"));
    }
}

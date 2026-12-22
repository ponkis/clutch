mod transfers;
pub use transfers::{
    PreviewKind, ServeMode, download, etag, http_modified, mime_type, preview_kind, serve_file,
    stream_to_file,
};

use crate::{Share, dav, page};
use axum::{
    body::Body,
    extract::Query,
    http::{HeaderMap, HeaderValue, Method, StatusCode, Uri, header},
    response::{Html, IntoResponse, Response},
};
use base64::{Engine, engine::general_purpose::STANDARD};
use hyper::{server::conn::http1, service::service_fn};
use hyper_util::rt::{TokioIo, TokioTimer};
use percent_encoding::{NON_ALPHANUMERIC, percent_decode_str, utf8_percent_encode};
use serde::Deserialize;
use std::{
    convert::Infallible,
    io::Read,
    net::IpAddr,
    sync::{Arc, atomic::Ordering},
    time::Duration,
};
use subtle::ConstantTimeEq;
use tokio::{net::TcpListener, sync::Semaphore, time};
use tokio_stream::StreamExt;

static CONNECTIONS: Semaphore = Semaphore::const_new(48);
const MAX_DRAIN_BYTES: usize = 64 * 1024;
const MAX_FORM_BYTES: usize = 16 * 1024;
const MAX_TEXT_PREVIEW_BYTES: usize = 64 * 1024;

/// A separate ephemeral port per link keeps credentials isolated.
/// Dropping the HTTP connection future also terminates in-flight streams.
pub async fn serve(listener: TcpListener, share: Arc<Share>) {
    let mut tick = time::interval(Duration::from_secs(1));
    while share.active() {
        let incoming = tokio::select! {
            biased;
            _ = share.cancel.cancelled() => break,
            _ = tick.tick() => continue,
            incoming = listener.accept() => incoming,
        };
        let Ok((socket, peer)) = incoming else {
            time::sleep(Duration::from_millis(100)).await;
            continue;
        };
        if !matches!(peer.ip(), IpAddr::V4(ip) if ip.is_private() || ip.is_loopback()) {
            continue;
        }
        let Ok(permit) = CONNECTIONS.try_acquire() else {
            continue;
        };
        let link = share.clone();
        tokio::spawn(async move {
            let _permit = permit;
            let cancel = link.cancel.clone();
            let service = service_fn(move |request: hyper::Request<hyper::body::Incoming>| {
                let link = link.clone();
                async move {
                    let (parts, incoming) = request.into_parts();
                    let body = Body::new(incoming);
                    let response = route(link, parts.method, parts.uri, parts.headers, body).await;
                    Ok::<_, Infallible>(harden(response))
                }
            });
            let mut http = http1::Builder::new();
            http.timer(TokioTimer::new())
                .max_buf_size(32 * 1024)
                .header_read_timeout(Duration::from_secs(10));
            tokio::select! {
                biased;
                _ = cancel.cancelled() => (),
                _ = http.serve_connection(TokioIo::new(socket), service) => (),
            }
        });
    }
    share.cancel.cancel();
}

fn harden(mut response: Response) -> Response {
    let is_preview = response.headers_mut().remove("x-clutch-preview").is_some();
    let csp = if is_preview {
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; media-src 'self'; frame-ancestors 'self'; base-uri 'none'; form-action 'none'"
    } else {
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; media-src 'self'; frame-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'"
    };
    for (key, value) in [
        ("cache-control", "private, no-store"),
        ("x-content-type-options", "nosniff"),
        ("referrer-policy", "no-referrer"),
        ("content-security-policy", csp),
        ("x-robots-tag", "noindex, nofollow"),
    ] {
        response
            .headers_mut()
            .insert(key, HeaderValue::from_static(value));
    }
    response
}

async fn drain_body(body: Body) {
    let mut stream = body.into_data_stream();
    let mut total = 0usize;
    while let Some(Ok(chunk)) = stream.next().await {
        total = total.saturating_add(chunk.len());
        if total >= MAX_DRAIN_BYTES {
            break;
        }
    }
}

async fn read_small_body(body: Body, limit: usize) -> Result<Vec<u8>, StatusCode> {
    let mut stream = body.into_data_stream();
    let mut data = Vec::new();
    while let Some(chunk) = stream.next().await {
        let bytes = chunk.map_err(|_| StatusCode::BAD_REQUEST)?;
        if data.len().saturating_add(bytes.len()) > limit {
            return Err(StatusCode::PAYLOAD_TOO_LARGE);
        }
        data.extend_from_slice(&bytes);
    }
    Ok(data)
}

fn pin_matches(expected: &str, supplied: &str) -> bool {
    let clean: String = supplied
        .chars()
        .filter(|c| !c.is_ascii_whitespace() && *c != '-')
        .collect();
    bool::from(expected.as_bytes().ct_eq(clean.as_bytes()))
}

fn basic_authenticated(share: &Share, headers: &HeaderMap) -> bool {
    let Some(expected_pin) = &share.password else {
        return false;
    };
    let Some(raw) = headers
        .get(header::AUTHORIZATION)
        .and_then(|v| v.to_str().ok())
    else {
        return false;
    };
    let Some((scheme, encoded)) = raw.trim().split_once(' ') else {
        return false;
    };
    if !scheme.eq_ignore_ascii_case("basic") {
        return false;
    }
    let Ok(decoded) = STANDARD.decode(encoded.trim()) else {
        return false;
    };
    let Ok(credentials) = std::str::from_utf8(&decoded) else {
        return false;
    };
    let Some((_user, pass)) = credentials.split_once(':') else {
        return false;
    };
    // Accept any username (clutch, guest, capitalized, etc.) as long as the PIN matches.
    pin_matches(expected_pin, pass)
}

fn cookie_authenticated(share: &Share, headers: &HeaderMap) -> bool {
    let Some(expected) = &share.cookie_token else {
        return false;
    };
    let cookie_name = format!("clutch_{}", share.id);
    for raw in headers.get_all(header::COOKIE) {
        let Ok(text) = raw.to_str() else {
            continue;
        };
        for pair in text.split(';') {
            let Some((k, v)) = pair.trim().split_once('=') else {
                continue;
            };
            if k == cookie_name && bool::from(expected.as_bytes().ct_eq(v.as_bytes())) {
                return true;
            }
        }
    }
    false
}

fn browser_authenticated(share: &Share, headers: &HeaderMap) -> bool {
    cookie_authenticated(share, headers) || basic_authenticated(share, headers)
}

fn unauthorized() -> Response {
    (
        StatusCode::UNAUTHORIZED,
        [(header::WWW_AUTHENTICATE, "Basic realm=\"Clutch\"")],
        "Enter the temporary PIN from the sender.",
    )
        .into_response()
}

fn missing() -> Response {
    (StatusCode::NOT_FOUND, Html(page::unavailable())).into_response()
}

fn redirect_folder(base: &str, relative: &str) -> Response {
    let location = format!(
        "{base}/?path={}",
        utf8_percent_encode(relative, NON_ALPHANUMERIC)
    );
    (StatusCode::SEE_OTHER, [(header::LOCATION, location)]).into_response()
}

fn parse_form_field(data: &[u8], key: &str) -> Option<String> {
    let text = std::str::from_utf8(data).ok()?;
    for pair in text.split('&') {
        let Some((k, v)) = pair.split_once('=') else {
            continue;
        };
        if k == key {
            let plus = v.replace('+', " ");
            return percent_decode_str(&plus).decode_utf8().ok().map(Into::into);
        }
    }
    None
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct Target {
    path: String,
    page: usize,
}

async fn route(
    share: Arc<Share>,
    method: Method,
    uri: Uri,
    headers: HeaderMap,
    body: Body,
) -> Response {
    if !share.active()
        || headers
            .get(header::HOST)
            .is_none_or(|v| v != share.addr.to_string().as_str())
    {
        drain_body(body).await;
        return missing();
    }
    let path = uri.path();
    let base = share.base();

    // Browser routes live cleanly under `/s/<id>/...`.
    if let Some(action) = path.strip_prefix(&base)
        && matches!(
            action,
            "" | "/"
                | "/unlock"
                | "/download"
                | "/preview"
                | "/zip"
                | "/upload"
                | "/mkdir"
                | "/delete"
        )
    {
        let action = action.to_owned();
        return route_browser(share, method, uri, headers, body, base, &action).await;
    }

    // WebDAV lives cleanly at root `/` (e.g. `http://192.168.1.66:64449/`) and `/dav/` alias.
    if share.dav && !path.starts_with("/s/") {
        if share.protect && !basic_authenticated(&share, &headers) {
            drain_body(body).await;
            return unauthorized();
        }
        let (dav_base, tail) = if path == "/dav" {
            ("/dav".to_owned(), "")
        } else if let Some(rest) = path.strip_prefix("/dav/") {
            ("/dav".to_owned(), rest)
        } else {
            (String::new(), path.strip_prefix('/').unwrap_or(path))
        };
        let Ok(relative) = percent_decode_str(tail.strip_suffix('/').unwrap_or(tail)).decode_utf8()
        else {
            drain_body(body).await;
            return StatusCode::BAD_REQUEST.into_response();
        };
        let stream_body = if method.as_str() == "PUT" {
            body
        } else {
            drain_body(body).await;
            Body::empty()
        };
        return dav::respond(
            share,
            method,
            headers,
            relative.into_owned(),
            dav_base,
            path.to_owned(),
            stream_body,
        )
        .await;
    }

    drain_body(body).await;
    missing()
}

async fn route_browser(
    share: Arc<Share>,
    method: Method,
    uri: Uri,
    headers: HeaderMap,
    body: Body,
    base: String,
    action: &str,
) -> Response {
    let Ok(Query(Target {
        path: relative,
        page,
    })) = Query::try_from_uri(&uri)
    else {
        drain_body(body).await;
        return StatusCode::BAD_REQUEST.into_response();
    };

    // PIN unlock form handler for protected shares.
    if action == "/unlock" {
        if method != Method::POST {
            drain_body(body).await;
            return StatusCode::METHOD_NOT_ALLOWED.into_response();
        }
        let Ok(form) = read_small_body(body, MAX_FORM_BYTES).await else {
            return StatusCode::BAD_REQUEST.into_response();
        };
        let next = parse_form_field(&form, "next").unwrap_or_default();
        let Some(expected) = &share.password else {
            return redirect_folder(&base, &next);
        };
        let supplied = parse_form_field(&form, "pin").unwrap_or_default();
        if pin_matches(expected, &supplied)
            && let Some(token) = &share.cookie_token
        {
            let cookie = format!(
                "clutch_{}={token}; Path={base}/; HttpOnly; SameSite=Lax",
                share.id
            );
            let location = format!(
                "{base}/?path={}",
                utf8_percent_encode(&next, NON_ALPHANUMERIC)
            );
            return (
                StatusCode::SEE_OTHER,
                [(header::SET_COOKIE, cookie), (header::LOCATION, location)],
            )
                .into_response();
        }
        let tries = share.failed_pins.fetch_add(1, Ordering::Relaxed) + 1;
        let delay = if tries >= 5 { 1000 } else { 250 };
        time::sleep(Duration::from_millis(delay)).await;
        return (
            StatusCode::UNAUTHORIZED,
            Html(page::pin_prompt(&base, &next, share.scope.name(), true)),
        )
            .into_response();
    }

    if share.protect && !browser_authenticated(&share, &headers) {
        drain_body(body).await;
        if matches!(action, "" | "/") && (method == Method::GET || method == Method::HEAD) {
            let mut resp = (
                StatusCode::UNAUTHORIZED,
                Html(page::pin_prompt(
                    &base,
                    &relative,
                    share.scope.name(),
                    false,
                )),
            )
                .into_response();
            if method == Method::HEAD {
                *resp.body_mut() = Body::empty();
            }
            return resp;
        }
        return unauthorized();
    }

    // Browser write endpoints (POST only, strictly gated on Access::ReadWrite).
    if matches!(action, "/upload" | "/mkdir" | "/delete") {
        if method != Method::POST {
            drain_body(body).await;
            return StatusCode::METHOD_NOT_ALLOWED.into_response();
        }
        if !share.access.can_write() || !share.scope.is_dir() || share.scope.is_bundle() {
            drain_body(body).await;
            return StatusCode::FORBIDDEN.into_response();
        }
        return match action {
            "/upload" => {
                match transfers::upload_multipart(share, relative.clone(), headers, body).await {
                    Ok(_) => redirect_folder(&base, &relative),
                    Err(status) => status.into_response(),
                }
            }
            "/mkdir" => {
                let Ok(form) = read_small_body(body, MAX_FORM_BYTES).await else {
                    return StatusCode::BAD_REQUEST.into_response();
                };
                let Some(folder_name) = parse_form_field(&form, "name") else {
                    return StatusCode::BAD_REQUEST.into_response();
                };
                let folder_name = folder_name.trim().to_owned();
                if folder_name.is_empty() || folder_name.contains(['/', '\\']) {
                    return StatusCode::BAD_REQUEST.into_response();
                }
                let target_rel = if relative.is_empty() {
                    folder_name
                } else {
                    format!("{relative}/{folder_name}")
                };
                let current = share.clone();
                let res =
                    tokio::task::spawn_blocking(move || current.scope.create_dir(&target_rel))
                        .await;
                match res {
                    Ok(Ok(())) => redirect_folder(&base, &relative),
                    Ok(Err(e)) if e.kind() == std::io::ErrorKind::AlreadyExists => {
                        redirect_folder(&base, &relative)
                    }
                    _ => StatusCode::FORBIDDEN.into_response(),
                }
            }
            "/delete" => {
                let Ok(form) = read_small_body(body, MAX_FORM_BYTES).await else {
                    return StatusCode::BAD_REQUEST.into_response();
                };
                let Some(item) = parse_form_field(&form, "item") else {
                    return StatusCode::BAD_REQUEST.into_response();
                };
                if item.is_empty() {
                    return StatusCode::FORBIDDEN.into_response();
                }
                let current = share.clone();
                let res = tokio::task::spawn_blocking(move || current.scope.remove(&item)).await;
                match res {
                    Ok(Ok(())) => redirect_folder(&base, &relative),
                    Ok(Err(e)) if e.kind() == std::io::ErrorKind::NotFound => {
                        redirect_folder(&base, &relative)
                    }
                    _ => StatusCode::FORBIDDEN.into_response(),
                }
            }
            _ => unreachable!(),
        };
    }

    drain_body(body).await;
    if method != Method::GET && method != Method::HEAD {
        return StatusCode::METHOD_NOT_ALLOWED.into_response();
    }
    match action {
        "/download" => download(share, relative, method, headers).await,
        "/preview" => serve_file(share, relative, method, headers, ServeMode::Preview).await,
        "/zip" => transfers::archive(share, relative, method).await,
        _ => {
            let current = share.clone();
            let result = tokio::task::spawn_blocking(move || {
                let entry = current.scope.entry(&relative).ok()?;
                let (children, text_preview) = if entry.is_dir {
                    (current.scope.list(&relative).ok()?, None)
                } else {
                    let snippet = if matches!(preview_kind(&entry.name), Some(PreviewKind::Text)) {
                        current.scope.file(&relative).ok().and_then(|file| {
                            let mut buf = Vec::new();
                            file.take((MAX_TEXT_PREVIEW_BYTES + 1) as u64)
                                .read_to_end(&mut buf)
                                .ok()?;
                            let truncated = buf.len() > MAX_TEXT_PREVIEW_BYTES;
                            if truncated {
                                buf.truncate(MAX_TEXT_PREVIEW_BYTES);
                            }
                            let text = String::from_utf8(buf).ok()?;
                            Some((text, truncated))
                        })
                    } else {
                        None
                    };
                    (vec![], snippet)
                };
                Some(page::render(page::Page {
                    page: page.max(1),
                    name: current.scope.name(),
                    base: &base,
                    relative: &relative,
                    entry: &entry,
                    children: &children,
                    remaining: current.remaining(),
                    can_write: current.access.can_write()
                        && current.scope.is_dir()
                        && !current.scope.is_bundle(),
                    text_preview: text_preview
                        .as_ref()
                        .map(|(text, truncated)| (text.as_str(), *truncated)),
                }))
            })
            .await;
            if let Ok(Some(content)) = result
                && share.active()
            {
                let mut response = Html(content).into_response();
                if method == Method::HEAD {
                    *response.body_mut() = Body::empty();
                }
                response
            } else {
                missing()
            }
        }
    }
}

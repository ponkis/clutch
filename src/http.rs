mod transfers;
pub use transfers::{PreviewKind, ServeMode, download, preview_kind, serve_file};

use crate::{Share, page, session::WebLocale};
use axum::{
    body::Body,
    extract::Query,
    http::{HeaderMap, HeaderValue, Method, StatusCode, Uri, header},
    response::{Html, IntoResponse, Response},
};
use hyper::{server::conn::http1, service::service_fn};
use hyper_util::rt::{TokioIo, TokioTimer};
use percent_encoding::{NON_ALPHANUMERIC, percent_decode_str, utf8_percent_encode};
use serde::Deserialize;
use std::{convert::Infallible, io::Read, net::IpAddr, sync::Arc, time::Duration};
use subtle::ConstantTimeEq;
use tokio::{net::TcpListener, sync::Semaphore, time};
use tokio_stream::StreamExt;

static CONNECTIONS: Semaphore = Semaphore::const_new(48);
const MAX_DRAIN_BYTES: usize = 64 * 1024;
const MAX_FORM_BYTES: usize = 16 * 1024;
const MAX_TEXT_PREVIEW_BYTES: usize = 64 * 1024;
const AUTH_COOKIE_NAME: &str = "clutch_auth";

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
        let peer_ip = peer.ip();
        tokio::spawn(async move {
            let _permit = permit;
            let cancel = link.cancel.clone();
            let service = service_fn(move |request: hyper::Request<hyper::body::Incoming>| {
                let link = link.clone();
                async move {
                    let (parts, incoming) = request.into_parts();
                    let body = Body::new(incoming);
                    let response =
                        route(link, peer_ip, parts.method, parts.uri, parts.headers, body).await;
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

fn valid_host(share: &Share, headers: &HeaderMap) -> bool {
    let Some(host) = headers.get(header::HOST).and_then(|v| v.to_str().ok()) else {
        return false;
    };
    let host = host.trim();
    host.eq_ignore_ascii_case(&share.addr.to_string())
        || host.eq_ignore_ascii_case(&share.addr.ip().to_string())
}

fn authenticated(share: &Share, headers: &HeaderMap) -> bool {
    let Some(expected_token) = &share.session_token else {
        return false;
    };
    for raw in headers.get_all(header::COOKIE) {
        let Ok(cookie_header) = raw.to_str() else {
            continue;
        };
        for pair in cookie_header.split(';') {
            let Some((name, value)) = pair.trim().split_once('=') else {
                continue;
            };
            if name.trim() == AUTH_COOKIE_NAME
                && bool::from(expected_token.as_bytes().ct_eq(value.trim().as_bytes()))
            {
                return true;
            }
        }
    }
    false
}

fn safe_next(base: &str, candidate: Option<&str>) -> String {
    let default = format!("{base}/");
    let Some(raw) = candidate else {
        return default;
    };
    let trimmed = raw.trim();
    if trimmed.starts_with(&default)
        && !trimmed.starts_with("//")
        && !trimmed.contains(['\r', '\n'])
    {
        trimmed.to_owned()
    } else {
        default
    }
}

fn pin_gate_response(
    status: StatusCode,
    locale: &WebLocale,
    base: &str,
    next: &str,
    error: page::PinError,
    method: &Method,
) -> Response {
    let mut response = (status, Html(page::pin_gate(locale, base, next, error))).into_response();
    if *method == Method::HEAD {
        *response.body_mut() = Body::empty();
    }
    response
}

fn missing(locale: &WebLocale) -> Response {
    (StatusCode::NOT_FOUND, Html(page::unavailable(locale))).into_response()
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
    peer_ip: IpAddr,
    method: Method,
    uri: Uri,
    headers: HeaderMap,
    body: Body,
) -> Response {
    let locale = share.current_locale();
    if !share.active() || !valid_host(&share, &headers) {
        drain_body(body).await;
        return missing(&locale);
    }
    let path = uri.path();
    let base = share.base();
    let Some(action) = path.strip_prefix(&base) else {
        drain_body(body).await;
        return missing(&locale);
    };
    if !matches!(
        action,
        "" | "/" | "/unlock" | "/download" | "/preview" | "/zip" | "/upload" | "/mkdir" | "/delete"
    ) {
        drain_body(body).await;
        return missing(&locale);
    }

    if action == "/unlock" {
        if !share.protect {
            drain_body(body).await;
            return (
                StatusCode::SEE_OTHER,
                [(header::LOCATION, format!("{base}/"))],
            )
                .into_response();
        }
        if method != Method::POST {
            drain_body(body).await;
            if method == Method::GET || method == Method::HEAD {
                return (
                    StatusCode::SEE_OTHER,
                    [(header::LOCATION, format!("{base}/"))],
                )
                    .into_response();
            }
            return StatusCode::METHOD_NOT_ALLOWED.into_response();
        }
        let locked = share
            .pin_throttle
            .lock()
            .map(|mut throttle| throttle.is_locked(peer_ip))
            .unwrap_or(false);
        if locked {
            drain_body(body).await;
            return pin_gate_response(
                StatusCode::TOO_MANY_REQUESTS,
                &locale,
                &base,
                &format!("{base}/"),
                page::PinError::Locked,
                &method,
            );
        }
        let Ok(form) = read_small_body(body, MAX_FORM_BYTES).await else {
            return StatusCode::BAD_REQUEST.into_response();
        };
        let next = safe_next(&base, parse_form_field(&form, "next").as_deref());
        let submitted: String = parse_form_field(&form, "pin")
            .unwrap_or_default()
            .chars()
            .filter(|c| !c.is_whitespace() && *c != '-')
            .take(12)
            .collect();
        let valid_pin_shape = submitted.len() == 8 && submitted.bytes().all(|b| b.is_ascii_digit());
        let matched = valid_pin_shape
            && share.pin.as_deref().is_some_and(|expected| {
                bool::from(expected.as_bytes().ct_eq(submitted.as_bytes()))
            });
        if matched {
            if let Ok(mut throttle) = share.pin_throttle.lock() {
                throttle.record_success(peer_ip);
            }
            let Some(token) = &share.session_token else {
                return StatusCode::INTERNAL_SERVER_ERROR.into_response();
            };
            let cookie = format!("{AUTH_COOKIE_NAME}={token}; Path={base}; HttpOnly; SameSite=Lax");
            return (
                StatusCode::SEE_OTHER,
                [(header::SET_COOKIE, cookie), (header::LOCATION, next)],
            )
                .into_response();
        }
        time::sleep(Duration::from_millis(250)).await;
        let now_locked = share
            .pin_throttle
            .lock()
            .map(|mut throttle| throttle.record_failure(peer_ip))
            .unwrap_or(false);
        return pin_gate_response(
            if now_locked {
                StatusCode::TOO_MANY_REQUESTS
            } else {
                StatusCode::UNAUTHORIZED
            },
            &locale,
            &base,
            &next,
            if now_locked {
                page::PinError::Locked
            } else {
                page::PinError::Invalid
            },
            &method,
        );
    }

    if share.protect && !authenticated(&share, &headers) {
        drain_body(body).await;
        if matches!(action, "" | "/") && matches!(method, Method::GET | Method::HEAD) {
            let return_to = safe_next(&base, uri.path_and_query().map(|pq| pq.as_str()));
            let locked = share
                .pin_throttle
                .lock()
                .map(|mut throttle| throttle.is_locked(peer_ip))
                .unwrap_or(false);
            let (status, error) = if locked {
                (StatusCode::TOO_MANY_REQUESTS, page::PinError::Locked)
            } else {
                (StatusCode::UNAUTHORIZED, page::PinError::None)
            };
            return pin_gate_response(status, &locale, &base, &return_to, error, &method);
        }
        return StatusCode::UNAUTHORIZED.into_response();
    }

    let Ok(Query(Target {
        path: relative,
        page,
    })) = Query::try_from_uri(&uri)
    else {
        drain_body(body).await;
        return StatusCode::BAD_REQUEST.into_response();
    };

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
                let invalid_folder_name = folder_name.is_empty()
                    || folder_name.chars().count() > 180
                    || matches!(folder_name.as_str(), "." | "..")
                    || folder_name.ends_with('.')
                    || folder_name.chars().any(|c| {
                        c.is_control()
                            || matches!(c, '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*')
                    });
                if invalid_folder_name {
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
            let page_locale = locale.clone();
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
                    locale: &page_locale,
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
                missing(&locale)
            }
        }
    }
}

mod transfers;
pub use transfers::download;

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
use percent_encoding::percent_decode_str;
use serde::Deserialize;
use std::{convert::Infallible, net::IpAddr, sync::Arc, time::Duration};
use subtle::ConstantTimeEq;
use tokio::{net::TcpListener, sync::Semaphore, time};

static CONNECTIONS: Semaphore = Semaphore::const_new(48);

/// A separate ephemeral port per link keeps browser Basic credentials isolated.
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
                    let (parts, _) = request.into_parts();
                    let response = route(link, parts.method, parts.uri, parts.headers).await;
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
    for (key, value) in [
        ("cache-control", "private, no-store"),
        ("x-content-type-options", "nosniff"),
        ("referrer-policy", "no-referrer"),
        (
            "content-security-policy",
            "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'",
        ),
        ("x-robots-tag", "noindex, nofollow"),
    ] {
        response
            .headers_mut()
            .insert(key, HeaderValue::from_static(value));
    }
    response
}

fn authenticated(share: &Share, headers: &HeaderMap) -> bool {
    let Some(password) = &share.password else {
        return false;
    };
    let expected = format!("Basic {}", STANDARD.encode(format!("guest:{password}")));
    headers
        .get(header::AUTHORIZATION)
        .is_some_and(|value| bool::from(expected.as_bytes().ct_eq(value.as_bytes())))
}

fn unauthorized() -> Response {
    (
        StatusCode::UNAUTHORIZED,
        [(header::WWW_AUTHENTICATE, "Basic realm=\"Clutch\"")],
        "Enter the temporary username and password from the sender.",
    )
        .into_response()
}

fn missing() -> Response {
    (StatusCode::NOT_FOUND, Html(page::unavailable())).into_response()
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct Target {
    path: String,
    page: usize,
}

async fn route(share: Arc<Share>, method: Method, uri: Uri, headers: HeaderMap) -> Response {
    if !share.active()
        || headers
            .get(header::HOST)
            .is_none_or(|v| v != share.addr.to_string().as_str())
    {
        return missing();
    }
    let path = uri.path();
    if share.dav
        && (path == "/dav"
            || path.starts_with("/dav/")
            || (path == "/" && method == Method::OPTIONS))
    {
        if method != Method::OPTIONS && !authenticated(&share, &headers) {
            return unauthorized();
        }
        let tail = path.strip_prefix("/dav/").unwrap_or("");
        let Ok(relative) = percent_decode_str(tail.strip_suffix('/').unwrap_or(tail)).decode_utf8()
        else {
            return StatusCode::BAD_REQUEST.into_response();
        };
        return dav::respond(share, method, headers, relative.into_owned(), "/dav".into()).await;
    }
    let base = share.base();
    let Some(action) = path.strip_prefix(&base) else {
        return missing();
    };
    if !matches!(action, "" | "/" | "/download" | "/zip") {
        return missing();
    }
    if share.protect && !authenticated(&share, &headers) {
        return unauthorized();
    }
    if method != Method::GET && method != Method::HEAD {
        return StatusCode::METHOD_NOT_ALLOWED.into_response();
    }
    let Ok(Query(Target {
        path: relative,
        page,
    })) = Query::try_from_uri(&uri)
    else {
        return StatusCode::BAD_REQUEST.into_response();
    };
    match action {
        "/download" => download(share, relative, method, headers).await,
        "/zip" => transfers::archive(share, relative, method).await,
        _ => {
            let current = share.clone();
            let result = tokio::task::spawn_blocking(move || {
                let entry = current.scope.entry(&relative).ok()?;
                let children = if entry.is_dir {
                    current.scope.list(&relative).ok()?
                } else {
                    vec![]
                };
                Some(page::render(page::Page {
                    page: page.max(1),
                    name: current.scope.name(),
                    base: &base,
                    relative: &relative,
                    entry: &entry,
                    children: &children,
                    remaining: current.remaining(),
                    access: current.access.as_str(),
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

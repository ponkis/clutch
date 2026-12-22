use super::missing;
use crate::{Share, session::Access};
use axum::{
    body::{Body, Bytes},
    http::{HeaderMap, Method, StatusCode, header},
    response::{IntoResponse, Response},
};
use percent_encoding::{NON_ALPHANUMERIC, utf8_percent_encode};
use std::{
    io::{self, Write},
    sync::{Arc, atomic::Ordering},
};
use tokio::{
    fs::File,
    io::{AsyncReadExt, AsyncSeekExt},
    sync::{Semaphore, mpsc},
};
use tokio_stream::wrappers::ReceiverStream;
use tokio_util::io::ReaderStream;

fn attachment(name: &str) -> String {
    let safe: String = name
        .chars()
        .map(|ch| {
            if ch.is_ascii_alphanumeric() || " ._-".contains(ch) {
                ch
            } else {
                '_'
            }
        })
        .collect();
    format!(
        "attachment; filename=\"{safe}\"; filename*=UTF-8''{}",
        utf8_percent_encode(name, NON_ALPHANUMERIC)
    )
}

fn range(value: &str, size: u64) -> Option<(u64, u64)> {
    let (start, end) = value.strip_prefix("bytes=")?.split_once('-')?;
    let last = size.checked_sub(1)?;
    if start.is_empty() {
        let count = end.parse::<u64>().ok()?;
        return (count > 0).then_some((size.saturating_sub(count), last));
    }
    let start = start.parse::<u64>().ok()?;
    let end = if end.is_empty() {
        last
    } else {
        end.parse::<u64>().ok()?.min(last)
    };
    (start <= end).then_some((start, end))
}

pub async fn download(
    share: Arc<Share>,
    relative: String,
    method: Method,
    headers: HeaderMap,
) -> Response {
    if share.access == Access::Browse {
        return StatusCode::FORBIDDEN.into_response();
    }
    let source = share.clone();
    let opened = tokio::task::spawn_blocking(move || {
        let entry = source.scope.entry(&relative)?;
        let file = source.scope.file(&relative)?;
        let size = file.metadata()?.len();
        io::Result::Ok((file, entry.name, size))
    })
    .await;
    let Ok(Ok((file, name, size))) = opened else {
        return missing();
    };
    if !share.active() {
        return missing();
    }
    let mut file = File::from_std(file);
    let mut response = Response::builder()
        .header(header::CONTENT_TYPE, "application/octet-stream")
        .header(header::CONTENT_DISPOSITION, attachment(&name))
        .header(header::ACCEPT_RANGES, "bytes");
    let length = if let Some(requested) = headers.get(header::RANGE)
        && !headers.contains_key(header::IF_RANGE)
    {
        let Some((start, end)) = requested.to_str().ok().and_then(|v| range(v, size)) else {
            return (
                StatusCode::RANGE_NOT_SATISFIABLE,
                [(header::CONTENT_RANGE, format!("bytes */{size}"))],
            )
                .into_response();
        };
        if file.seek(io::SeekFrom::Start(start)).await.is_err() {
            return missing();
        }
        response = response
            .status(StatusCode::PARTIAL_CONTENT)
            .header(header::CONTENT_RANGE, format!("bytes {start}-{end}/{size}"));
        end - start + 1
    } else {
        size
    };
    let body = if method == Method::HEAD {
        Body::empty()
    } else {
        share.downloads.fetch_add(1, Ordering::Relaxed);
        Body::from_stream(ReaderStream::with_capacity(file.take(length), 128 * 1024))
    };
    response
        .header(header::CONTENT_LENGTH, length)
        .body(body)
        .unwrap()
}

// The ZIP writer is synchronous. A bounded bridge applies backpressure and
// stops the worker on a disconnected client without buffering whole folders.
type Chunk = io::Result<Bytes>;
struct Channel(mpsc::Sender<Chunk>);

impl Write for Channel {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        let n = bytes.len().min(128 * 1024);
        self.0
            .blocking_send(Ok(Bytes::copy_from_slice(&bytes[..n])))
            .map_err(|_| io::ErrorKind::BrokenPipe)?;
        Ok(n)
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

static ARCHIVES: Semaphore = Semaphore::const_new(3);

pub async fn archive(share: Arc<Share>, relative: String, method: Method) -> Response {
    if share.access != Access::Archive {
        return StatusCode::FORBIDDEN.into_response();
    }
    let Ok(permit) = ARCHIVES.try_acquire() else {
        return StatusCode::TOO_MANY_REQUESTS.into_response();
    };
    let source = share.clone();
    let Ok((Ok(entry), relative)) =
        tokio::task::spawn_blocking(move || (source.scope.entry(&relative), relative)).await
    else {
        return missing();
    };
    if !entry.is_dir || !share.active() {
        return missing();
    }
    let body = if method == Method::HEAD {
        Body::empty()
    } else {
        let (tx, rx) = mpsc::channel(4);
        share.downloads.fetch_add(1, Ordering::Relaxed);
        tokio::task::spawn_blocking(move || {
            let _permit = permit;
            let mut sink = io::BufWriter::with_capacity(128 * 1024, Channel(tx.clone()));
            if let Err(e) = share
                .scope
                .zip(&relative, &mut sink)
                .and_then(|_| sink.flush())
            {
                let _ = tx.blocking_send(Err(e));
            }
        });
        Body::from_stream(ReceiverStream::new(rx))
    };
    Response::builder()
        .header(header::CONTENT_TYPE, "application/zip")
        .header(
            header::CONTENT_DISPOSITION,
            attachment(&format!("{}.zip", entry.name)),
        )
        .body(body)
        .unwrap()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn resume_and_suffix() {
        assert_eq!(range("bytes=1-", 9), Some((1, 8)));
        assert_eq!(range("bytes=-2", 9), Some((7, 8)));
        assert_eq!(range("bytes=2-99", 9), Some((2, 8)));
        for v in [
            "bytes=9-",
            "bytes=-0",
            "bytes=5-2",
            "bytes=0-1,3-5",
            "nonsense",
        ] {
            assert_eq!(range(v, 9), None);
        }
        assert_eq!(range("bytes=0-", 0), None);
    }
}

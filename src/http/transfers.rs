use super::missing;
use crate::Share;
use axum::{
    body::{Body, Bytes},
    http::{HeaderMap, HeaderValue, Method, StatusCode, header},
    response::{IntoResponse, Response},
};
use percent_encoding::{NON_ALPHANUMERIC, utf8_percent_encode};
use std::{
    io::{self, Write},
    sync::{Arc, atomic::Ordering},
    time::{SystemTime, UNIX_EPOCH},
};
use tokio::{
    fs::File,
    io::{AsyncReadExt, AsyncSeekExt, AsyncWriteExt},
    sync::{Semaphore, mpsc},
};
use tokio_stream::{StreamExt, wrappers::ReceiverStream};
use tokio_util::io::ReaderStream;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PreviewKind {
    Image,
    Video,
    Audio,
    Pdf,
    Text,
}

pub fn mime_type(name: &str) -> &'static str {
    let ext = name.rsplit_once('.').map_or("", |(_, ext)| ext);
    match ext.to_ascii_lowercase().as_str() {
        "jpg" | "jpeg" => "image/jpeg",
        "png" => "image/png",
        "gif" => "image/gif",
        "webp" => "image/webp",
        "avif" => "image/avif",
        "bmp" => "image/bmp",
        "ico" => "image/x-icon",
        "heic" | "heif" => "image/heic",
        "mp4" | "m4v" => "video/mp4",
        "webm" => "video/webm",
        "mov" => "video/quicktime",
        "ogv" => "video/ogg",
        "mp3" => "audio/mpeg",
        "wav" => "audio/wav",
        "ogg" | "oga" => "audio/ogg",
        "m4a" => "audio/mp4",
        "flac" => "audio/flac",
        "aac" => "audio/aac",
        "pdf" => "application/pdf",
        "txt" | "md" | "markdown" | "log" | "json" | "csv" | "xml" | "yaml" | "yml" | "toml"
        | "ini" | "cfg" | "conf" | "rs" | "cs" | "js" | "ts" | "jsx" | "tsx" | "py" | "c"
        | "cpp" | "h" | "hpp" | "java" | "go" | "css" | "html" | "htm" | "sh" | "ps1" | "bat"
        | "sql" | "rtf" => "text/plain; charset=utf-8",
        "zip" => "application/zip",
        _ => "application/octet-stream",
    }
}

pub fn preview_kind(name: &str) -> Option<PreviewKind> {
    let ext = name.rsplit_once('.').map_or("", |(_, ext)| ext);
    match ext.to_ascii_lowercase().as_str() {
        "jpg" | "jpeg" | "png" | "gif" | "webp" | "avif" | "bmp" | "ico" | "heic" | "heif" => {
            Some(PreviewKind::Image)
        }
        "mp4" | "m4v" | "webm" | "mov" | "ogv" => Some(PreviewKind::Video),
        "mp3" | "wav" | "ogg" | "oga" | "m4a" | "flac" | "aac" => Some(PreviewKind::Audio),
        "pdf" => Some(PreviewKind::Pdf),
        "txt" | "md" | "markdown" | "log" | "json" | "csv" | "xml" | "yaml" | "yml" | "toml"
        | "ini" | "cfg" | "conf" | "rs" | "cs" | "js" | "ts" | "jsx" | "tsx" | "py" | "c"
        | "cpp" | "h" | "hpp" | "java" | "go" | "css" | "html" | "htm" | "sh" | "ps1" | "bat"
        | "sql" => Some(PreviewKind::Text),
        _ => None,
    }
}

pub fn etag(size: u64, modified: Option<SystemTime>) -> String {
    let secs = modified
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map_or(0, |d| d.as_secs());
    format!("\"{size}-{secs}\"")
}

pub fn http_modified(modified: Option<SystemTime>) -> Option<String> {
    let time = modified.filter(|t| {
        t.duration_since(UNIX_EPOCH)
            .is_ok_and(|d| d.as_secs() < 253_402_300_800)
    })?;
    Some(httpdate::fmt_http_date(time))
}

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

#[derive(Clone, Copy)]
pub enum ServeMode {
    Download,
    Preview,
    Dav,
}

pub async fn serve_file(
    share: Arc<Share>,
    relative: String,
    method: Method,
    headers: HeaderMap,
    mode: ServeMode,
) -> Response {
    let source = share.clone();
    let opened = tokio::task::spawn_blocking(move || {
        let entry = source.scope.entry(&relative)?;
        let file = source.scope.file(&relative)?;
        let meta = file.metadata()?;
        io::Result::Ok((file, entry.name, meta.len(), meta.modified().ok()))
    })
    .await;
    let Ok(Ok((file, name, size, modified))) = opened else {
        return missing();
    };
    if !share.active() {
        return missing();
    }
    let (content_type, disposition, count_download) = match mode {
        ServeMode::Download => ("application/octet-stream", Some(attachment(&name)), true),
        ServeMode::Preview => {
            if preview_kind(&name).is_none() {
                return StatusCode::UNSUPPORTED_MEDIA_TYPE.into_response();
            }
            (mime_type(&name), Some("inline".to_owned()), false)
        }
        ServeMode::Dav => (mime_type(&name), None, true),
    };
    let mut file = File::from_std(file);
    let mut response = Response::builder()
        .header(header::CONTENT_TYPE, content_type)
        .header(header::ACCEPT_RANGES, "bytes")
        .header(header::ETAG, etag(size, modified));
    if let Some(disposition) = disposition {
        response = response.header(header::CONTENT_DISPOSITION, disposition);
    }
    if let Some(last_modified) = http_modified(modified) {
        response = response.header(header::LAST_MODIFIED, last_modified);
    }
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
        if count_download {
            share.downloads.fetch_add(1, Ordering::Relaxed);
        }
        Body::from_stream(ReaderStream::with_capacity(file.take(length), 128 * 1024))
    };
    let mut built = response
        .header(header::CONTENT_LENGTH, length)
        .body(body)
        .unwrap();
    if matches!(mode, ServeMode::Preview) {
        built
            .headers_mut()
            .insert("x-clutch-preview", HeaderValue::from_static("1"));
    }
    built
}

pub async fn download(
    share: Arc<Share>,
    relative: String,
    method: Method,
    headers: HeaderMap,
) -> Response {
    serve_file(share, relative, method, headers, ServeMode::Download).await
}

pub async fn stream_to_file(share: &Share, body: Body, mut file: File) -> Result<(), StatusCode> {
    let mut stream = body.into_data_stream();
    while let Some(chunk) = stream.next().await {
        if !share.active() {
            return Err(StatusCode::NOT_FOUND);
        }
        let bytes = chunk.map_err(|_| StatusCode::BAD_REQUEST)?;
        file.write_all(&bytes)
            .await
            .map_err(|_| StatusCode::INSUFFICIENT_STORAGE)?;
    }
    file.flush()
        .await
        .map_err(|_| StatusCode::INSUFFICIENT_STORAGE)?;
    Ok(())
}

/// Streams a `multipart/form-data` browser upload directly into confined files.
/// Returns the number of uploaded files.
pub async fn upload_multipart(
    share: Arc<Share>,
    parent_rel: String,
    headers: HeaderMap,
    body: Body,
) -> Result<usize, StatusCode> {
    if !share.access.can_write() || !share.scope.is_dir() {
        return Err(StatusCode::FORBIDDEN);
    }
    let content_type = headers
        .get(header::CONTENT_TYPE)
        .and_then(|v| v.to_str().ok())
        .ok_or(StatusCode::BAD_REQUEST)?;
    let boundary = extract_boundary(content_type).ok_or(StatusCode::BAD_REQUEST)?;
    let delimiter = format!("\r\n--{boundary}").into_bytes();
    let first_boundary = format!("--{boundary}").into_bytes();

    let mut stream = body.into_data_stream();
    let mut buf: Vec<u8> = Vec::with_capacity(64 * 1024);
    let mut eof = false;

    // Locate the first boundary.
    loop {
        if let Some(pos) = find_subslice(&buf, &first_boundary) {
            buf.drain(..pos + first_boundary.len());
            break;
        }
        if buf.len() > 64 * 1024 || !read_more(&share, &mut stream, &mut buf).await? {
            return Err(StatusCode::BAD_REQUEST);
        }
    }

    let mut uploaded = 0usize;
    loop {
        // After boundary: either "--" (end) or "\r\n" (next part).
        while buf.len() < 2 && !eof {
            if !read_more(&share, &mut stream, &mut buf).await? {
                eof = true;
            }
        }
        if buf.starts_with(b"--") {
            break;
        }
        if !buf.starts_with(b"\r\n") {
            return Err(StatusCode::BAD_REQUEST);
        }
        buf.drain(..2);

        // Read part headers up to \r\n\r\n.
        let header_end = loop {
            if let Some(pos) = find_subslice(&buf, b"\r\n\r\n") {
                break pos;
            }
            if buf.len() > 16 * 1024 || !read_more(&share, &mut stream, &mut buf).await? {
                return Err(StatusCode::BAD_REQUEST);
            }
        };
        let header_block = std::str::from_utf8(&buf[..header_end])
            .map_err(|_| StatusCode::BAD_REQUEST)?
            .to_owned();
        buf.drain(..header_end + 4);

        let filename = extract_filename(&header_block).filter(|n| !n.is_empty());
        let mut target_file: Option<File> = if let Some(raw_name) = filename {
            let clean = raw_name
                .rsplit(['/', '\\'])
                .next()
                .unwrap_or("")
                .trim()
                .to_owned();
            if clean.is_empty() {
                None
            } else {
                let target_share = share.clone();
                let parent = parent_rel.clone();
                let opened = tokio::task::spawn_blocking(move || {
                    target_share.scope.create_unique_file(&parent, &clean)
                })
                .await
                .map_err(|_| StatusCode::INTERNAL_SERVER_ERROR)?;
                match opened {
                    Ok((_final_name, std_file)) => {
                        uploaded += 1;
                        Some(File::from_std(std_file))
                    }
                    Err(e) if e.kind() == io::ErrorKind::PermissionDenied => {
                        return Err(StatusCode::FORBIDDEN);
                    }
                    Err(_) => return Err(StatusCode::BAD_REQUEST),
                }
            }
        } else {
            None
        };

        // Stream part body until "\r\n--boundary".
        loop {
            if let Some(pos) = find_subslice(&buf, &delimiter) {
                if let Some(file) = target_file.as_mut() {
                    file.write_all(&buf[..pos])
                        .await
                        .map_err(|_| StatusCode::INSUFFICIENT_STORAGE)?;
                    file.flush()
                        .await
                        .map_err(|_| StatusCode::INSUFFICIENT_STORAGE)?;
                }
                buf.drain(..pos + delimiter.len());
                break;
            }
            if buf.len() > delimiter.len() {
                let safe_len = buf.len() - delimiter.len();
                if let Some(file) = target_file.as_mut() {
                    file.write_all(&buf[..safe_len])
                        .await
                        .map_err(|_| StatusCode::INSUFFICIENT_STORAGE)?;
                }
                buf.drain(..safe_len);
            }
            if !read_more(&share, &mut stream, &mut buf).await? {
                return Err(StatusCode::BAD_REQUEST);
            }
        }
    }
    Ok(uploaded)
}

async fn read_more(
    share: &Share,
    stream: &mut axum::body::BodyDataStream,
    buf: &mut Vec<u8>,
) -> Result<bool, StatusCode> {
    if !share.active() {
        return Err(StatusCode::NOT_FOUND);
    }
    match stream.next().await {
        Some(Ok(chunk)) => {
            buf.extend_from_slice(&chunk);
            Ok(true)
        }
        Some(Err(_)) => Err(StatusCode::BAD_REQUEST),
        None => Ok(false),
    }
}

fn find_subslice(haystack: &[u8], needle: &[u8]) -> Option<usize> {
    haystack.windows(needle.len()).position(|w| w == needle)
}

fn extract_boundary(content_type: &str) -> Option<String> {
    let mut parts = content_type.split(';');
    if !parts
        .next()?
        .trim()
        .eq_ignore_ascii_case("multipart/form-data")
    {
        return None;
    }
    for param in parts {
        let Some((k, v)) = param.split_once('=') else {
            continue;
        };
        if k.trim().eq_ignore_ascii_case("boundary") {
            let val = v.trim().trim_matches('"');
            if !val.is_empty() && val.len() <= 128 {
                return Some(val.to_owned());
            }
        }
    }
    None
}

fn extract_filename(headers: &str) -> Option<String> {
    for line in headers.lines() {
        let Some((name, value)) = line.split_once(':') else {
            continue;
        };
        if !name.trim().eq_ignore_ascii_case("content-disposition") {
            continue;
        }
        for param in value.split(';') {
            let Some((k, v)) = param.split_once('=') else {
                continue;
            };
            if k.trim().eq_ignore_ascii_case("filename") {
                return Some(v.trim().trim_matches('"').to_owned());
            }
        }
    }
    None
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

    #[test]
    fn multipart_header_parsing() {
        assert_eq!(
            extract_boundary("multipart/form-data; boundary=----WebKitFormBoundary123"),
            Some("----WebKitFormBoundary123".to_owned())
        );
        assert_eq!(
            extract_boundary("multipart/form-data; charset=utf-8; boundary=\"abc\""),
            Some("abc".to_owned())
        );
        assert_eq!(
            extract_filename("Content-Disposition: form-data; name=\"file\"; filename=\"pic.png\""),
            Some("pic.png".to_owned())
        );
    }
}

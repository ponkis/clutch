//! LocalSend v2.1 LAN protocol server, UDP multicast discovery, and outbound push client.
//!
//! Interoperates directly with native LocalSend apps on iOS, Android, macOS, Windows, and Linux:
//! - UDP multicast discovery on `224.0.0.167:53317` pinned to the chosen local IPv4 adapter
//! - Self-signed HTTPS (TLS 1.2/1.3) listener with SHA-256 certificate fingerprint
//! - Outbound push (`prepare-upload` -> streaming `upload` -> `cancel`) to nearby devices
//! - Inbound receive (`prepare-upload` -> streaming `upload`) when share is Read & write
//! - Reverse download (`prepare-download` -> `download`) and `/register` + `/info` endpoints

use crate::{Share, session::secret};
use axum::{
    body::{Body, Bytes},
    extract::Query,
    http::{Method, Request, StatusCode, Uri, header},
    response::{IntoResponse, Response},
};
use hyper::{
    client::conn::http1 as client_http1, server::conn::http1 as server_http1, service::service_fn,
};
use hyper_util::rt::{TokioIo, TokioTimer};
use percent_encoding::{NON_ALPHANUMERIC, utf8_percent_encode};
use rcgen::{CertificateParams, DistinguishedName, DnType, KeyPair, SanType};
use rustls::{
    ClientConfig, DigitallySignedStruct, Error as TlsError, ServerConfig, SignatureScheme,
    client::danger::{HandshakeSignatureValid, ServerCertVerified, ServerCertVerifier},
    crypto::CryptoProvider,
    pki_types::{CertificateDer, PrivateKeyDer, PrivatePkcs8KeyDer, ServerName, UnixTime},
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use socket2::{Domain, Protocol, Socket, Type};
use std::{
    collections::HashMap,
    convert::Infallible,
    io,
    net::{IpAddr, Ipv4Addr, SocketAddr, SocketAddrV4, UdpSocket as StdUdpSocket},
    sync::{
        Arc, RwLock as StdRwLock,
        atomic::{AtomicUsize, Ordering},
    },
    time::{Duration, Instant},
};
use subtle::ConstantTimeEq;
use tokio::{
    fs::File,
    io::{AsyncReadExt, AsyncWriteExt},
    net::{TcpListener, TcpStream, UdpSocket},
    sync::{Mutex, RwLock, Semaphore, mpsc},
    time,
};
use tokio_rustls::{TlsAcceptor, TlsConnector};
use tokio_stream::{StreamExt, wrappers::ReceiverStream};
use tokio_util::io::ReaderStream;
use tokio_util::sync::CancellationToken;

pub const DEFAULT_PORT: u16 = 53317;
const MULTICAST_ADDR: Ipv4Addr = Ipv4Addr::new(224, 0, 0, 167);
const MAX_JSON_BYTES: usize = 512 * 1024;
const MAX_SEND_FILES: usize = 10_000;
const MAX_PEERS: usize = 128;
const MAX_SESSIONS: usize = 32;
const CHUNK_SIZE: usize = 64 * 1024;
static LS_CONNECTIONS: Semaphore = Semaphore::const_new(48);

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct DeviceDto {
    alias: String,
    #[serde(default)]
    version: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    device_model: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    device_type: Option<String>,
    fingerprint: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    port: Option<u16>,
    #[serde(skip_serializing_if = "Option::is_none")]
    protocol: Option<String>,
    #[serde(default)]
    download: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    announce: Option<bool>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct FileMetaDto {
    id: String,
    file_name: String,
    size: u64,
    file_type: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    sha256: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    preview: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct PrepareUploadRequest {
    info: DeviceDto,
    files: HashMap<String, FileMetaDto>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct PrepareUploadResponse {
    session_id: String,
    files: HashMap<String, String>,
}

#[derive(Debug, Clone)]
struct Peer {
    fingerprint: String,
    alias: String,
    device_model: Option<String>,
    device_type: String,
    ip: Ipv4Addr,
    port: u16,
    protocol: String,
    download: bool,
    last_seen: Instant,
}

impl Peer {
    fn to_json(&self) -> Value {
        json!({
            "fingerprint": self.fingerprint,
            "alias": self.alias,
            "deviceModel": self.device_model,
            "deviceType": self.device_type,
            "ip": self.ip.to_string(),
            "port": self.port,
            "protocol": self.protocol,
            "download": self.download,
        })
    }
}

#[derive(Debug, Clone, Default)]
struct TransferState {
    status: String,
    peer_fingerprint: Option<String>,
    peer_alias: Option<String>,
    files_total: usize,
    files_sent: usize,
    bytes_total: u64,
    bytes_sent: u64,
    current_file: Option<String>,
    message: String,
}

impl TransferState {
    fn idle() -> Self {
        Self {
            status: "idle".to_owned(),
            ..Self::default()
        }
    }

    fn to_json(&self) -> Value {
        json!({
            "status": self.status,
            "peerFingerprint": self.peer_fingerprint,
            "peerAlias": self.peer_alias,
            "filesTotal": self.files_total,
            "filesSent": self.files_sent,
            "bytesTotal": self.bytes_total,
            "bytesSent": self.bytes_sent,
            "currentFile": self.current_file,
            "message": self.message,
        })
    }
}

struct DownloadSession {
    files: HashMap<String, String>, // file_id -> relative Scope path
}

struct IncomingFile {
    file_name: String,
    token: String,
}

struct IncomingSession {
    peer_ip: IpAddr,
    files: HashMap<String, IncomingFile>,
}

struct SendItem {
    id: String,
    relative: String,
    file_name: String,
    size: u64,
    file_type: String,
}

/// Accepts self-signed LocalSend LAN TLS certificates while still enforcing valid
/// TLS 1.2/1.3 handshake signatures from the peer's private key.
#[derive(Debug)]
struct LocalSendCertVerifier(Arc<CryptoProvider>);

impl ServerCertVerifier for LocalSendCertVerifier {
    fn verify_server_cert(
        &self,
        _end_entity: &CertificateDer<'_>,
        _intermediates: &[CertificateDer<'_>],
        _server_name: &ServerName<'_>,
        _ocsp_response: &[u8],
        _now: UnixTime,
    ) -> Result<ServerCertVerified, TlsError> {
        Ok(ServerCertVerified::assertion())
    }

    fn verify_tls12_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, TlsError> {
        rustls::crypto::verify_tls12_signature(
            message,
            cert,
            dss,
            &self.0.signature_verification_algorithms,
        )
    }

    fn verify_tls13_signature(
        &self,
        message: &[u8],
        cert: &CertificateDer<'_>,
        dss: &DigitallySignedStruct,
    ) -> Result<HandshakeSignatureValid, TlsError> {
        rustls::crypto::verify_tls13_signature(
            message,
            cert,
            dss,
            &self.0.signature_verification_algorithms,
        )
    }

    fn supported_verify_schemes(&self) -> Vec<SignatureScheme> {
        self.0.signature_verification_algorithms.supported_schemes()
    }
}

fn hex_upper(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789ABCDEF";
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(HEX[(b >> 4) as usize] as char);
        out.push(HEX[(b & 0x0F) as usize] as char);
    }
    out
}

#[allow(deprecated)]
fn generate_tls(ip: Ipv4Addr) -> Result<(TlsAcceptor, TlsConnector, String), &'static str> {
    let provider = Arc::new(rustls::crypto::ring::default_provider());
    let key_pair = KeyPair::generate().map_err(|_| "Could not generate a LocalSend TLS key.")?;
    let mut params = CertificateParams::default();
    let mut dn = DistinguishedName::new();
    dn.push(DnType::CommonName, "Clutch");
    params.distinguished_name = dn;
    params.subject_alt_names = vec![
        SanType::IpAddress(IpAddr::V4(ip)),
        SanType::DnsName(
            "localhost"
                .try_into()
                .map_err(|_| "Could not configure LocalSend certificate.")?,
        ),
    ];
    let cert = params
        .self_signed(&key_pair)
        .map_err(|_| "Could not generate a LocalSend TLS certificate.")?;
    let cert_der = cert.der().to_vec();
    let fingerprint = hex_upper(&Sha256::digest(&cert_der));

    let server_cfg = ServerConfig::builder_with_provider(provider.clone())
        .with_safe_default_protocol_versions()
        .map_err(|_| "Could not configure LocalSend TLS.")?
        .with_no_client_auth()
        .with_single_cert(
            vec![CertificateDer::from(cert_der)],
            PrivateKeyDer::Pkcs8(PrivatePkcs8KeyDer::from(key_pair.serialize_der())),
        )
        .map_err(|_| "Could not initialize LocalSend TLS server.")?;

    let client_cfg = ClientConfig::builder_with_provider(provider.clone())
        .with_safe_default_protocol_versions()
        .map_err(|_| "Could not configure LocalSend TLS client.")?
        .dangerous()
        .with_custom_certificate_verifier(Arc::new(LocalSendCertVerifier(provider)))
        .with_no_client_auth();

    Ok((
        TlsAcceptor::from(Arc::new(server_cfg)),
        TlsConnector::from(Arc::new(client_cfg)),
        fingerprint,
    ))
}

fn localsend_mime(name: &str) -> &'static str {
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
        "svg" => "image/svg+xml",
        "mp4" | "m4v" => "video/mp4",
        "webm" => "video/webm",
        "mov" => "video/quicktime",
        "mkv" => "video/x-matroska",
        "avi" => "video/x-msvideo",
        "mp3" => "audio/mpeg",
        "wav" => "audio/wav",
        "ogg" | "oga" => "audio/ogg",
        "m4a" => "audio/mp4",
        "flac" => "audio/flac",
        "aac" => "audio/aac",
        "pdf" => "application/pdf",
        "txt" | "md" | "log" | "csv" | "json" | "xml" | "yaml" | "yml" | "toml" => "text/plain",
        "zip" => "application/zip",
        _ => "application/octet-stream",
    }
}

fn bind_multicast(ip: Ipv4Addr) -> io::Result<UdpSocket> {
    let sock = Socket::new(Domain::IPV4, Type::DGRAM, Some(Protocol::UDP))?;
    sock.set_reuse_address(true)?;
    sock.set_nonblocking(true)?;
    let bind_addr = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, DEFAULT_PORT);
    if sock.bind(&bind_addr.into()).is_err() {
        let fallback = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, 0);
        sock.bind(&fallback.into())?;
    }
    if !ip.is_loopback() {
        let _ = sock.join_multicast_v4(&MULTICAST_ADDR, &ip);
        let _ = sock.set_multicast_if_v4(&ip);
        let _ = sock.set_multicast_loop_v4(false);
    }
    let std_sock: StdUdpSocket = sock.into();
    UdpSocket::from_std(std_sock)
}

struct ScanGuard(Arc<AtomicUsize>);

impl ScanGuard {
    fn new(counter: Arc<AtomicUsize>) -> Self {
        counter.fetch_add(1, Ordering::Relaxed);
        Self(counter)
    }
}

impl Drop for ScanGuard {
    fn drop(&mut self) {
        self.0.fetch_sub(1, Ordering::Relaxed);
    }
}

pub struct LocalSendHandle {
    pub addr: SocketAddr,
    alias: Arc<StdRwLock<String>>,
    pub fingerprint: String,
    ip: Ipv4Addr,
    connector: TlsConnector,
    peers: RwLock<HashMap<String, Peer>>,
    transfer: RwLock<TransferState>,
    transfer_cancel: Mutex<Option<CancellationToken>>,
    download_sessions: RwLock<HashMap<String, DownloadSession>>,
    incoming_sessions: RwLock<HashMap<String, IncomingSession>>,
    active_scans: Arc<AtomicUsize>,
    announce_tx: mpsc::Sender<ScanGuard>,
}

pub struct BoundLocalSend {
    pub handle: Arc<LocalSendHandle>,
    listener: TcpListener,
    acceptor: TlsAcceptor,
    announce_rx: mpsc::Receiver<ScanGuard>,
}

impl BoundLocalSend {
    pub async fn bind(ip: Ipv4Addr, alias: Arc<StdRwLock<String>>) -> Result<Self, &'static str> {
        let (acceptor, connector, fingerprint) = generate_tls(ip)?;
        let listener = match TcpListener::bind((ip, DEFAULT_PORT)).await {
            Ok(l) => l,
            Err(_) => TcpListener::bind((ip, 0))
                .await
                .map_err(|_| "Could not start the LocalSend listener on that network.")?,
        };
        let addr = listener
            .local_addr()
            .map_err(|_| "Could not determine the LocalSend address.")?;
        let (announce_tx, announce_rx) = mpsc::channel(8);
        let handle = Arc::new(LocalSendHandle {
            addr,
            alias,
            fingerprint,
            ip,
            connector,
            peers: RwLock::new(HashMap::new()),
            transfer: RwLock::new(TransferState::idle()),
            transfer_cancel: Mutex::new(None),
            download_sessions: RwLock::new(HashMap::new()),
            incoming_sessions: RwLock::new(HashMap::new()),
            active_scans: Arc::new(AtomicUsize::new(0)),
            announce_tx,
        });
        Ok(Self {
            handle,
            listener,
            acceptor,
            announce_rx,
        })
    }

    pub fn spawn(self, share: Arc<Share>) {
        let handle = self.handle.clone();
        let https_share = share.clone();
        tokio::spawn(serve_https(
            self.listener,
            self.acceptor,
            handle.clone(),
            https_share,
        ));
        tokio::spawn(run_discovery(handle, share, self.announce_rx));
    }
}

impl LocalSendHandle {
    pub fn alias(&self) -> String {
        self.alias
            .read()
            .map(|guard| guard.clone())
            .unwrap_or_else(|_| "Clutch".to_owned())
    }

    pub fn reannounce(&self) {
        if !self.ip.is_loopback() {
            let guard = ScanGuard::new(self.active_scans.clone());
            let _ = self.announce_tx.try_send(guard);
        }
    }

    fn announce_dto(&self, announce: Option<bool>) -> DeviceDto {
        DeviceDto {
            alias: self.alias(),
            version: "2.1".to_owned(),
            device_model: Some("Windows".to_owned()),
            device_type: Some("desktop".to_owned()),
            fingerprint: self.fingerprint.clone(),
            port: Some(self.addr.port()),
            protocol: Some("https".to_owned()),
            download: true,
            announce,
        }
    }

    fn info_dto(&self) -> DeviceDto {
        DeviceDto {
            alias: self.alias(),
            version: "2.1".to_owned(),
            device_model: Some("Windows".to_owned()),
            device_type: Some("desktop".to_owned()),
            fingerprint: self.fingerprint.clone(),
            port: None,
            protocol: None,
            download: true,
            announce: None,
        }
    }

    pub async fn snapshot(&self, refresh: bool) -> Value {
        if refresh {
            self.reannounce();
        }
        let mut peers: Vec<Peer> = self.peers.read().await.values().cloned().collect();
        peers.sort_by_key(|a| a.alias.to_lowercase());
        let transfer = self.transfer.read().await.to_json();
        json!({
            "alias": self.alias(),
            "addr": self.addr.to_string(),
            "port": self.addr.port(),
            "devices": peers.into_iter().map(|p| p.to_json()).collect::<Vec<_>>(),
            "transfer": transfer,
            "scanning": self.active_scans.load(Ordering::Relaxed) > 0,
        })
    }

    async fn upsert_peer(&self, ip: Ipv4Addr, dto: DeviceDto) -> Option<Peer> {
        if dto.fingerprint.is_empty()
            || dto.fingerprint.eq_ignore_ascii_case(&self.fingerprint)
            || dto.alias.trim().is_empty()
        {
            return None;
        }
        let protocol = match dto.protocol.as_deref() {
            Some(p) if p.eq_ignore_ascii_case("http") => "http".to_owned(),
            _ => "https".to_owned(),
        };
        let port = dto.port.filter(|&p| p > 0).unwrap_or(DEFAULT_PORT);
        let peer = Peer {
            fingerprint: dto.fingerprint.clone(),
            alias: dto.alias.trim().to_owned(),
            device_model: dto.device_model,
            device_type: dto.device_type.unwrap_or_else(|| "mobile".to_owned()),
            ip,
            port,
            protocol,
            download: dto.download,
            last_seen: Instant::now(),
        };
        let mut guard = self.peers.write().await;
        if guard.len() >= MAX_PEERS
            && !guard.contains_key(&peer.fingerprint)
            && let Some(oldest) = guard
                .iter()
                .min_by_key(|(_, p)| p.last_seen)
                .map(|(k, _)| k.clone())
        {
            guard.remove(&oldest);
        }
        guard.insert(peer.fingerprint.clone(), peer.clone());
        Some(peer)
    }

    pub async fn probe_ip(&self, target_ip: Ipv4Addr, port: u16) -> Result<Value, &'static str> {
        if !(target_ip.is_private() || target_ip.is_loopback()) {
            return Err("Enter a private local network IPv4 address.");
        }
        let port = if port == 0 { DEFAULT_PORT } else { port };
        let addr = SocketAddr::new(IpAddr::V4(target_ip), port);
        let payload = serde_json::to_vec(&self.announce_dto(None))
            .map_err(|_| "Could not encode discovery request.")?;

        for proto in ["https", "http"] {
            if let Ok((status, body)) = send_request(
                &self.connector,
                proto,
                addr,
                Method::POST,
                "/api/localsend/v2/register",
                Body::from(payload.clone()),
                Some(payload.len() as u64),
                Some("application/json"),
                Duration::from_secs(4),
            )
            .await
                && status == StatusCode::OK
                && let Ok(mut dto) = serde_json::from_slice::<DeviceDto>(&body)
            {
                dto.port = Some(port);
                dto.protocol = Some(proto.to_owned());
                if let Some(peer) = self.upsert_peer(target_ip, dto).await {
                    return Ok(peer.to_json());
                }
            }
        }
        Err("No LocalSend device responded at that IP. Make sure LocalSend is open on that device.")
    }

    pub async fn cancel_send(&self) {
        if let Some(tok) = self.transfer_cancel.lock().await.take() {
            tok.cancel();
        }
    }

    pub async fn start_send(
        self: &Arc<Self>,
        share: Arc<Share>,
        peer_fingerprint: &str,
        pin: Option<String>,
    ) -> Result<(), &'static str> {
        let peer = self
            .peers
            .read()
            .await
            .get(peer_fingerprint)
            .cloned()
            .ok_or("Device is no longer available. Refresh and try again.")?;

        // Cancel any previous in-flight transfer cleanly before starting a new one.
        self.cancel_send().await;

        let pin = pin.and_then(|raw| {
            let cleaned: String = raw
                .chars()
                .filter(|c| !c.is_control())
                .take(32)
                .collect::<String>()
                .trim()
                .to_owned();
            if cleaned.is_empty() {
                None
            } else {
                Some(cleaned)
            }
        });

        let cancel = share.cancel.child_token();
        *self.transfer_cancel.lock().await = Some(cancel.clone());
        {
            let mut st = self.transfer.write().await;
            *st = TransferState {
                status: "waiting".to_owned(),
                peer_fingerprint: Some(peer.fingerprint.clone()),
                peer_alias: Some(peer.alias.clone()),
                files_total: 0,
                files_sent: 0,
                bytes_total: 0,
                bytes_sent: 0,
                current_file: None,
                message: format!("Waiting for {} to accept…", peer.alias),
            };
        }

        let handle = self.clone();
        tokio::spawn(async move {
            run_push_transfer(handle, share, peer, pin, cancel).await;
        });
        Ok(())
    }
}

fn enumerate_share_files(share: &Share) -> io::Result<Vec<SendItem>> {
    let mut items = Vec::new();
    if !share.scope.is_dir() {
        let entry = share.scope.entry("")?;
        items.push(SendItem {
            id: "f0".to_owned(),
            relative: String::new(),
            file_type: localsend_mime(&entry.name).to_owned(),
            file_name: entry.name,
            size: entry.size,
        });
        return Ok(items);
    }

    let mut stack = vec![String::new()];
    while let Some(dir) = stack.pop() {
        let children = share.scope.list(&dir)?;
        for child in children {
            let rel = if dir.is_empty() {
                child.name.clone()
            } else {
                format!("{dir}/{}", child.name)
            };
            if child.is_dir {
                stack.push(rel);
            } else {
                if items.len() >= MAX_SEND_FILES {
                    return Err(io::Error::other(
                        "Too many files for a single LocalSend transfer.",
                    ));
                }
                let idx = items.len();
                items.push(SendItem {
                    id: format!("f{idx}"),
                    file_type: localsend_mime(&child.name).to_owned(),
                    file_name: rel.clone(),
                    relative: rel,
                    size: child.size,
                });
            }
        }
    }
    Ok(items)
}

async fn run_push_transfer(
    handle: Arc<LocalSendHandle>,
    share: Arc<Share>,
    peer: Peer,
    pin: Option<String>,
    cancel: CancellationToken,
) {
    let enum_share = share.clone();
    let Ok(Ok(items)) =
        tokio::task::spawn_blocking(move || enumerate_share_files(&enum_share)).await
    else {
        set_transfer_error(&handle, "Could not read files for LocalSend.").await;
        return;
    };
    if items.is_empty() {
        set_transfer_error(&handle, "No visible files to send in this selection.").await;
        return;
    }

    let total_bytes: u64 = items.iter().map(|i| i.size).sum();
    let total_files = items.len();
    {
        let mut st = handle.transfer.write().await;
        st.files_total = total_files;
        st.bytes_total = total_bytes;
    }

    let mut meta_map = HashMap::with_capacity(items.len());
    for item in &items {
        meta_map.insert(
            item.id.clone(),
            FileMetaDto {
                id: item.id.clone(),
                file_name: item.file_name.clone(),
                size: item.size,
                file_type: item.file_type.clone(),
                sha256: None,
                preview: None,
            },
        );
    }

    let req_body = PrepareUploadRequest {
        info: handle.announce_dto(None),
        files: meta_map,
    };
    let Ok(json_bytes) = serde_json::to_vec(&req_body) else {
        set_transfer_error(&handle, "Could not encode LocalSend request.").await;
        return;
    };
    let path = match pin.as_deref().filter(|p| !p.is_empty()) {
        Some(pin_val) => format!(
            "/api/localsend/v2/prepare-upload?pin={}",
            utf8_percent_encode(pin_val, NON_ALPHANUMERIC)
        ),
        None => "/api/localsend/v2/prepare-upload".to_owned(),
    };
    let peer_addr = SocketAddr::new(IpAddr::V4(peer.ip), peer.port);

    let prep_result = tokio::select! {
        biased;
        _ = cancel.cancelled() => {
            set_transfer_cancelled(&handle).await;
            return;
        }
        res = send_request(
            &handle.connector,
            &peer.protocol,
            peer_addr,
            Method::POST,
            &path,
            Body::from(json_bytes.clone()),
            Some(json_bytes.len() as u64),
            Some("application/json"),
            Duration::from_secs(90),
        ) => res,
    };

    let (status, resp_body) = match prep_result {
        Ok(r) => r,
        Err(msg) => {
            set_transfer_error(&handle, msg).await;
            return;
        }
    };

    match status {
        StatusCode::NO_CONTENT => {
            let mut st = handle.transfer.write().await;
            st.status = "completed".to_owned();
            st.files_sent = total_files;
            st.bytes_sent = total_bytes;
            st.message = format!("Sent to {}", peer.alias);
            return;
        }
        StatusCode::UNAUTHORIZED => {
            let mut st = handle.transfer.write().await;
            st.status = "pin_required".to_owned();
            st.message = format!("{} requires a PIN to receive files.", peer.alias);
            return;
        }
        StatusCode::FORBIDDEN => {
            set_transfer_error(&handle, &format!("Declined by {}.", peer.alias)).await;
            return;
        }
        StatusCode::CONFLICT => {
            set_transfer_error(
                &handle,
                &format!("{} is busy with another transfer.", peer.alias),
            )
            .await;
            return;
        }
        StatusCode::OK => {}
        other => {
            set_transfer_error(
                &handle,
                &format!("{} returned HTTP {}.", peer.alias, other.as_u16()),
            )
            .await;
            return;
        }
    }

    let Ok(prep) = serde_json::from_slice::<PrepareUploadResponse>(&resp_body) else {
        set_transfer_error(&handle, "Unexpected response from receiver.").await;
        return;
    };

    let accepted: Vec<(&SendItem, &String)> = items
        .iter()
        .filter_map(|item| prep.files.get(&item.id).map(|tok| (item, tok)))
        .collect();
    let accepted_total = accepted.len();
    let accepted_bytes: u64 = accepted.iter().map(|(item, _)| item.size).sum();

    {
        let mut st = handle.transfer.write().await;
        st.status = "sending".to_owned();
        st.files_total = accepted_total;
        st.bytes_total = accepted_bytes;
        st.files_sent = 0;
        st.bytes_sent = 0;
        st.message = format!("Sending to {}…", peer.alias);
    }

    let mut cumulative_bytes = 0u64;
    for (idx, (item, token)) in accepted.iter().enumerate() {
        if cancel.is_cancelled() || !share.active() {
            notify_cancel(
                &handle.connector,
                &peer.protocol,
                peer_addr,
                &prep.session_id,
            )
            .await;
            set_transfer_cancelled(&handle).await;
            return;
        }
        {
            let mut st = handle.transfer.write().await;
            st.current_file = Some(item.file_name.clone());
            st.message = format!(
                "Sending {} of {} ({})…",
                idx + 1,
                accepted_total,
                item.file_name
            );
        }

        let open_share = share.clone();
        let rel = item.relative.clone();
        let Ok(Ok(std_file)) =
            tokio::task::spawn_blocking(move || open_share.scope.file(&rel)).await
        else {
            notify_cancel(
                &handle.connector,
                &peer.protocol,
                peer_addr,
                &prep.session_id,
            )
            .await;
            set_transfer_error(&handle, &format!("Could not read {}.", item.file_name)).await;
            return;
        };

        let upload_path = format!(
            "/api/localsend/v2/upload?sessionId={}&fileId={}&token={}",
            utf8_percent_encode(&prep.session_id, NON_ALPHANUMERIC),
            utf8_percent_encode(&item.id, NON_ALPHANUMERIC),
            utf8_percent_encode(token, NON_ALPHANUMERIC),
        );

        let (tx, rx) = mpsc::channel::<io::Result<Bytes>>(4);
        let prog_handle = handle.clone();
        let prog_cancel = cancel.clone();
        let base_bytes = cumulative_bytes;
        let reader_task = tokio::spawn(async move {
            let mut file = File::from_std(std_file);
            let mut buf = vec![0u8; CHUNK_SIZE];
            let mut sent_this = 0u64;
            loop {
                if prog_cancel.is_cancelled() {
                    let _ = tx
                        .send(Err(io::Error::from(io::ErrorKind::Interrupted)))
                        .await;
                    return;
                }
                match file.read(&mut buf).await {
                    Ok(0) => break,
                    Ok(n) => {
                        sent_this += n as u64;
                        if tx
                            .send(Ok(Bytes::copy_from_slice(&buf[..n])))
                            .await
                            .is_err()
                        {
                            return;
                        }
                        if let Ok(mut st) = prog_handle.transfer.try_write() {
                            st.bytes_sent = base_bytes + sent_this;
                        }
                    }
                    Err(e) => {
                        let _ = tx.send(Err(e)).await;
                        return;
                    }
                }
            }
        });

        let body = Body::from_stream(ReceiverStream::new(rx));
        let upload_res = tokio::select! {
            biased;
            _ = cancel.cancelled() => {
                reader_task.abort();
                notify_cancel(&handle.connector, &peer.protocol, peer_addr, &prep.session_id).await;
                set_transfer_cancelled(&handle).await;
                return;
            }
            res = send_request(
                &handle.connector,
                &peer.protocol,
                peer_addr,
                Method::POST,
                &upload_path,
                body,
                Some(item.size),
                Some("application/octet-stream"),
                Duration::from_secs(3600),
            ) => res,
        };
        let _ = reader_task.await;

        match upload_res {
            Ok((StatusCode::OK, _)) => {
                cumulative_bytes += item.size;
                share.downloads.fetch_add(1, Ordering::Relaxed);
                let mut st = handle.transfer.write().await;
                st.files_sent = idx + 1;
                st.bytes_sent = cumulative_bytes;
            }
            Ok((status, _)) => {
                notify_cancel(
                    &handle.connector,
                    &peer.protocol,
                    peer_addr,
                    &prep.session_id,
                )
                .await;
                set_transfer_error(
                    &handle,
                    &format!("Transfer rejected (HTTP {}).", status.as_u16()),
                )
                .await;
                return;
            }
            Err(msg) => {
                notify_cancel(
                    &handle.connector,
                    &peer.protocol,
                    peer_addr,
                    &prep.session_id,
                )
                .await;
                set_transfer_error(&handle, msg).await;
                return;
            }
        }
    }

    let mut st = handle.transfer.write().await;
    st.status = "completed".to_owned();
    st.files_sent = accepted_total;
    st.bytes_sent = accepted_bytes;
    st.message = if accepted_total == 1 {
        format!("Sent 1 file to {}", peer.alias)
    } else {
        format!("Sent {accepted_total} files to {}", peer.alias)
    };
}

async fn set_transfer_error(handle: &LocalSendHandle, msg: &str) {
    let mut st = handle.transfer.write().await;
    st.status = "error".to_owned();
    st.message = msg.to_owned();
}

async fn set_transfer_cancelled(handle: &LocalSendHandle) {
    let mut st = handle.transfer.write().await;
    st.status = "cancelled".to_owned();
    st.message = "Transfer cancelled.".to_owned();
}

async fn notify_cancel(connector: &TlsConnector, proto: &str, addr: SocketAddr, session_id: &str) {
    let path = format!(
        "/api/localsend/v2/cancel?sessionId={}",
        utf8_percent_encode(session_id, NON_ALPHANUMERIC)
    );
    let _ = send_request(
        connector,
        proto,
        addr,
        Method::POST,
        &path,
        Body::empty(),
        Some(0),
        None,
        Duration::from_secs(3),
    )
    .await;
}

#[allow(clippy::too_many_arguments)]
async fn send_request(
    connector: &TlsConnector,
    proto: &str,
    addr: SocketAddr,
    method: Method,
    path_and_query: &str,
    body: Body,
    content_length: Option<u64>,
    content_type: Option<&str>,
    timeout: Duration,
) -> Result<(StatusCode, Vec<u8>), &'static str> {
    let tcp = time::timeout(Duration::from_secs(5), TcpStream::connect(addr))
        .await
        .map_err(|_| "Timed out connecting to LocalSend device.")?
        .map_err(|_| "Could not reach LocalSend device on the network.")?;

    let mut req_builder = Request::builder()
        .method(method)
        .uri(path_and_query)
        .header(header::HOST, addr.to_string())
        .header(header::CONNECTION, "close");
    if let Some(len) = content_length {
        req_builder = req_builder.header(header::CONTENT_LENGTH, len);
    }
    if let Some(ct) = content_type {
        req_builder = req_builder.header(header::CONTENT_TYPE, ct);
    }
    let request = req_builder
        .body(body)
        .map_err(|_| "Could not build LocalSend request.")?;

    let response = if proto.eq_ignore_ascii_case("https") {
        let server_name = ServerName::IpAddress(addr.ip().into());
        let tls = time::timeout(Duration::from_secs(5), connector.connect(server_name, tcp))
            .await
            .map_err(|_| "TLS handshake timed out.")?
            .map_err(|_| "TLS handshake with LocalSend device failed.")?;
        let (mut sender, conn) = client_http1::handshake(TokioIo::new(tls))
            .await
            .map_err(|_| "Could not open HTTPS connection.")?;
        tokio::spawn(async move {
            let _ = conn.await;
        });
        time::timeout(timeout, sender.send_request(request))
            .await
            .map_err(|_| "LocalSend device did not respond in time.")?
            .map_err(|_| "LocalSend transfer connection interrupted.")?
    } else {
        let (mut sender, conn) = client_http1::handshake(TokioIo::new(tcp))
            .await
            .map_err(|_| "Could not open HTTP connection.")?;
        tokio::spawn(async move {
            let _ = conn.await;
        });
        time::timeout(timeout, sender.send_request(request))
            .await
            .map_err(|_| "LocalSend device did not respond in time.")?
            .map_err(|_| "LocalSend transfer connection interrupted.")?
    };

    let status = response.status();
    let mut stream = Body::new(response.into_body()).into_data_stream();
    let mut bytes = Vec::new();
    while let Some(chunk) = stream.next().await {
        let data = chunk.map_err(|_| "Connection closed while reading response.")?;
        if bytes.len().saturating_add(data.len()) > MAX_JSON_BYTES {
            return Err("Response from LocalSend device was too large.");
        }
        bytes.extend_from_slice(&data);
    }
    Ok((status, bytes))
}

async fn run_discovery(
    handle: Arc<LocalSendHandle>,
    share: Arc<Share>,
    mut announce_rx: mpsc::Receiver<ScanGuard>,
) {
    let Ok(socket) = bind_multicast(handle.ip) else {
        return;
    };
    let socket = Arc::new(socket);
    let target = SocketAddr::new(IpAddr::V4(MULTICAST_ADDR), DEFAULT_PORT);

    // Trigger an initial discovery burst right away.
    if !handle.ip.is_loopback() {
        let initial_guard = ScanGuard::new(handle.active_scans.clone());
        spawn_announce_burst(
            socket.clone(),
            handle.clone(),
            target,
            share.cancel.clone(),
            initial_guard,
        );
    }

    let mut buf = vec![0u8; 8192];
    let mut periodic = time::interval(Duration::from_secs(20));
    periodic.set_missed_tick_behavior(time::MissedTickBehavior::Skip);

    while share.active() {
        tokio::select! {
            biased;
            _ = share.cancel.cancelled() => break,
            Some(guard) = announce_rx.recv() => {
                spawn_announce_burst(socket.clone(), handle.clone(), target, share.cancel.clone(), guard);
            }
            _ = periodic.tick() => {
                if !handle.ip.is_loopback()
                    && let Ok(bytes) = serde_json::to_vec(&handle.announce_dto(Some(false)))
                {
                    let _ = socket.send_to(&bytes, target).await;
                }
            }
            recv = socket.recv_from(&mut buf) => {
                let Ok((n, from)) = recv else { continue };
                let IpAddr::V4(peer_ip) = from.ip() else { continue };
                let Ok(dto) = serde_json::from_slice::<DeviceDto>(&buf[..n]) else { continue };
                let wants_reply = dto.announce == Some(true);
                if let Some(peer) = handle.upsert_peer(peer_ip, dto).await && wants_reply {
                    let reply_handle = handle.clone();
                    let reply_socket = socket.clone();
                    tokio::spawn(async move {
                        let peer_addr = SocketAddr::new(IpAddr::V4(peer.ip), peer.port);
                        if let Ok(payload) = serde_json::to_vec(&reply_handle.announce_dto(None)) {
                            let res = send_request(
                                &reply_handle.connector,
                                &peer.protocol,
                                peer_addr,
                                Method::POST,
                                "/api/localsend/v2/register",
                                Body::from(payload.clone()),
                                Some(payload.len() as u64),
                                Some("application/json"),
                                Duration::from_secs(3),
                            )
                            .await;
                            if res.is_err()
                                && let Ok(udp_reply) = serde_json::to_vec(&reply_handle.announce_dto(Some(false)))
                            {
                                let _ = reply_socket.send_to(&udp_reply, target).await;
                            }
                        }
                    });
                }
            }
        }
    }
}

fn spawn_announce_burst(
    socket: Arc<UdpSocket>,
    handle: Arc<LocalSendHandle>,
    target: SocketAddr,
    cancel: CancellationToken,
    guard: ScanGuard,
) {
    if handle.ip.is_loopback() {
        return;
    }
    tokio::spawn(async move {
        let _scan_guard = guard;
        let Ok(bytes) = serde_json::to_vec(&handle.announce_dto(Some(true))) else {
            return;
        };
        for delay in [0u64, 250, 1000] {
            if delay > 0 {
                tokio::select! {
                    _ = cancel.cancelled() => return,
                    _ = time::sleep(Duration::from_millis(delay)) => {}
                }
            }
            if cancel.is_cancelled() {
                return;
            }
            let _ = socket.send_to(&bytes, target).await;
        }
    });
}

async fn serve_https(
    listener: TcpListener,
    acceptor: TlsAcceptor,
    handle: Arc<LocalSendHandle>,
    share: Arc<Share>,
) {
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
        let Ok(permit) = LS_CONNECTIONS.try_acquire() else {
            continue;
        };
        let acceptor = acceptor.clone();
        let handle = handle.clone();
        let share = share.clone();
        tokio::spawn(async move {
            let _permit = permit;
            let cancel = share.cancel.clone();
            let tls = match time::timeout(Duration::from_secs(8), acceptor.accept(socket)).await {
                Ok(Ok(stream)) => stream,
                _ => return,
            };
            let peer_ip = peer.ip();
            let service = service_fn(move |request: hyper::Request<hyper::body::Incoming>| {
                let handle = handle.clone();
                let share = share.clone();
                async move {
                    let (parts, incoming) = request.into_parts();
                    let body = Body::new(incoming);
                    let response =
                        route_server(handle, share, peer_ip, parts.method, parts.uri, body).await;
                    Ok::<_, Infallible>(response)
                }
            });
            let mut http = server_http1::Builder::new();
            http.timer(TokioTimer::new())
                .max_buf_size(32 * 1024)
                .header_read_timeout(Duration::from_secs(15));
            tokio::select! {
                biased;
                _ = cancel.cancelled() => (),
                _ = http.serve_connection(TokioIo::new(tls), service) => (),
            }
        });
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct LsQuery {
    pin: Option<String>,
    session_id: Option<String>,
    file_id: Option<String>,
    token: Option<String>,
}

async fn verify_pin(
    share: &Share,
    peer_ip: IpAddr,
    provided: Option<&str>,
) -> Result<(), StatusCode> {
    let Some(expected) = &share.pin else {
        return Ok(());
    };
    if let Ok(mut throttle) = share.pin_throttle.lock()
        && throttle.is_locked(peer_ip)
    {
        return Err(StatusCode::TOO_MANY_REQUESTS);
    }
    let Some(raw) = provided else {
        return Err(StatusCode::UNAUTHORIZED);
    };
    let cleaned: String = raw
        .chars()
        .filter(|c| !c.is_whitespace() && *c != '-')
        .collect();
    if bool::from(expected.as_bytes().ct_eq(cleaned.as_bytes())) {
        if let Ok(mut throttle) = share.pin_throttle.lock() {
            throttle.record_success(peer_ip);
        }
        return Ok(());
    }
    time::sleep(Duration::from_millis(250)).await;
    let locked = share
        .pin_throttle
        .lock()
        .map(|mut throttle| throttle.record_failure(peer_ip))
        .unwrap_or(false);
    Err(if locked {
        StatusCode::TOO_MANY_REQUESTS
    } else {
        StatusCode::UNAUTHORIZED
    })
}

fn json_response(status: StatusCode, value: Value) -> Response {
    let bytes = serde_json::to_vec(&value).unwrap_or_else(|_| b"{}".to_vec());
    Response::builder()
        .status(status)
        .header(header::CONTENT_TYPE, "application/json; charset=utf-8")
        .body(Body::from(bytes))
        .unwrap()
}

async fn read_body_limited(body: Body, limit: usize) -> Result<Vec<u8>, StatusCode> {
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

async fn route_server(
    handle: Arc<LocalSendHandle>,
    share: Arc<Share>,
    peer_ip: IpAddr,
    method: Method,
    uri: Uri,
    body: Body,
) -> Response {
    if !share.active() {
        return StatusCode::NOT_FOUND.into_response();
    }
    let query = Query::<LsQuery>::try_from_uri(&uri)
        .map(|q| q.0)
        .unwrap_or_default();

    match (method, uri.path()) {
        (Method::GET, "/api/localsend/v2/info") => {
            json_response(StatusCode::OK, json!(handle.info_dto()))
        }
        (Method::POST, "/api/localsend/v2/register") => {
            let Ok(raw) = read_body_limited(body, MAX_JSON_BYTES).await else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            if let Ok(dto) = serde_json::from_slice::<DeviceDto>(&raw)
                && let IpAddr::V4(v4) = peer_ip
            {
                let _ = handle.upsert_peer(v4, dto).await;
            }
            json_response(StatusCode::OK, json!(handle.info_dto()))
        }
        (Method::POST, "/api/localsend/v2/prepare-download") => {
            if let Err(status) = verify_pin(&share, peer_ip, query.pin.as_deref()).await {
                return status.into_response();
            }
            let enum_share = share.clone();
            let Ok(Ok(items)) =
                tokio::task::spawn_blocking(move || enumerate_share_files(&enum_share)).await
            else {
                return StatusCode::INTERNAL_SERVER_ERROR.into_response();
            };
            let Ok(session_id) = secret::<12>() else {
                return StatusCode::INTERNAL_SERVER_ERROR.into_response();
            };
            let mut file_dtos = HashMap::with_capacity(items.len());
            let mut id_map = HashMap::with_capacity(items.len());
            for item in items {
                id_map.insert(item.id.clone(), item.relative);
                file_dtos.insert(
                    item.id.clone(),
                    FileMetaDto {
                        id: item.id,
                        file_name: item.file_name,
                        size: item.size,
                        file_type: item.file_type,
                        sha256: None,
                        preview: None,
                    },
                );
            }
            {
                let mut sessions = handle.download_sessions.write().await;
                if sessions.len() >= MAX_SESSIONS {
                    sessions.clear();
                }
                sessions.insert(session_id.clone(), DownloadSession { files: id_map });
            }
            json_response(
                StatusCode::OK,
                json!({
                    "info": handle.info_dto(),
                    "sessionId": session_id,
                    "files": file_dtos,
                }),
            )
        }
        (Method::GET, "/api/localsend/v2/download") => {
            let (Some(sid), Some(fid)) = (query.session_id.as_deref(), query.file_id.as_deref())
            else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            let rel = {
                let sessions = handle.download_sessions.read().await;
                sessions.get(sid).and_then(|s| s.files.get(fid)).cloned()
            };
            let Some(relative) = rel else {
                return StatusCode::NOT_FOUND.into_response();
            };
            let open_share = share.clone();
            let opened = tokio::task::spawn_blocking(move || {
                let file = open_share.scope.file(&relative)?;
                let size = file.metadata()?.len();
                io::Result::Ok((file, size))
            })
            .await;
            let Ok(Ok((file, size))) = opened else {
                return StatusCode::NOT_FOUND.into_response();
            };
            share.downloads.fetch_add(1, Ordering::Relaxed);
            Response::builder()
                .status(StatusCode::OK)
                .header(header::CONTENT_TYPE, "application/octet-stream")
                .header(header::CONTENT_LENGTH, size)
                .body(Body::from_stream(ReaderStream::with_capacity(
                    File::from_std(file),
                    128 * 1024,
                )))
                .unwrap()
        }
        (Method::POST, "/api/localsend/v2/prepare-upload") => {
            if !share.access.can_write() || !share.scope.is_dir() || share.scope.is_bundle() {
                return StatusCode::FORBIDDEN.into_response();
            }
            if let Err(status) = verify_pin(&share, peer_ip, query.pin.as_deref()).await {
                return status.into_response();
            }
            let Ok(raw) = read_body_limited(body, MAX_JSON_BYTES).await else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            let Ok(req) = serde_json::from_slice::<PrepareUploadRequest>(&raw) else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            if let IpAddr::V4(v4) = peer_ip {
                let _ = handle.upsert_peer(v4, req.info).await;
            }
            if req.files.is_empty() || req.files.len() > MAX_SEND_FILES {
                return StatusCode::BAD_REQUEST.into_response();
            }
            let Ok(session_id) = secret::<12>() else {
                return StatusCode::INTERNAL_SERVER_ERROR.into_response();
            };
            let mut tokens = HashMap::with_capacity(req.files.len());
            let mut incoming = HashMap::with_capacity(req.files.len());
            for (fid, meta) in req.files {
                let Ok(tok) = secret::<12>() else {
                    return StatusCode::INTERNAL_SERVER_ERROR.into_response();
                };
                tokens.insert(fid.clone(), tok.clone());
                incoming.insert(
                    fid,
                    IncomingFile {
                        file_name: meta.file_name,
                        token: tok,
                    },
                );
            }
            {
                let mut sessions = handle.incoming_sessions.write().await;
                if sessions.len() >= MAX_SESSIONS {
                    return StatusCode::CONFLICT.into_response();
                }
                sessions.insert(
                    session_id.clone(),
                    IncomingSession {
                        peer_ip,
                        files: incoming,
                    },
                );
            }
            json_response(
                StatusCode::OK,
                json!(PrepareUploadResponse {
                    session_id,
                    files: tokens,
                }),
            )
        }
        (Method::POST, "/api/localsend/v2/upload") => {
            if !share.access.can_write() || !share.scope.is_dir() || share.scope.is_bundle() {
                return StatusCode::FORBIDDEN.into_response();
            }
            let (Some(sid), Some(fid), Some(tok)) = (
                query.session_id.as_deref(),
                query.file_id.as_deref(),
                query.token.as_deref(),
            ) else {
                return StatusCode::BAD_REQUEST.into_response();
            };
            let file_name = {
                let mut sessions = handle.incoming_sessions.write().await;
                let Some(sess) = sessions.get_mut(sid) else {
                    return StatusCode::FORBIDDEN.into_response();
                };
                if sess.peer_ip != peer_ip {
                    return StatusCode::FORBIDDEN.into_response();
                }
                let Some(entry) = sess.files.get(fid) else {
                    return StatusCode::FORBIDDEN.into_response();
                };
                if !bool::from(entry.token.as_bytes().ct_eq(tok.as_bytes())) {
                    return StatusCode::FORBIDDEN.into_response();
                }
                let name = entry.file_name.clone();
                sess.files.remove(fid);
                if sess.files.is_empty() {
                    sessions.remove(sid);
                }
                name
            };

            let write_share = share.clone();
            let opened =
                tokio::task::spawn_blocking(move || create_incoming_file(&write_share, &file_name))
                    .await;
            let Ok(Ok(std_file)) = opened else {
                return StatusCode::FORBIDDEN.into_response();
            };
            let mut file = File::from_std(std_file);
            let mut stream = body.into_data_stream();
            while let Some(chunk) = stream.next().await {
                if !share.active() {
                    return StatusCode::NOT_FOUND.into_response();
                }
                let Ok(bytes) = chunk else {
                    return StatusCode::BAD_REQUEST.into_response();
                };
                if file.write_all(&bytes).await.is_err() {
                    return StatusCode::INSUFFICIENT_STORAGE.into_response();
                }
            }
            if file.flush().await.is_err() {
                return StatusCode::INSUFFICIENT_STORAGE.into_response();
            }
            StatusCode::OK.into_response()
        }
        (Method::POST, "/api/localsend/v2/cancel") => {
            if let Some(sid) = query.session_id.as_deref() {
                handle.incoming_sessions.write().await.remove(sid);
                handle.download_sessions.write().await.remove(sid);
            }
            StatusCode::OK.into_response()
        }
        _ => StatusCode::NOT_FOUND.into_response(),
    }
}

fn create_incoming_file(share: &Share, raw_name: &str) -> io::Result<std::fs::File> {
    let normalized = raw_name.replace('\\', "/");
    let parts: Vec<&str> = normalized
        .split('/')
        .map(str::trim)
        .filter(|p| !p.is_empty() && *p != "." && *p != "..")
        .collect();
    let Some((leaf, dirs)) = parts.split_last() else {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Invalid file name",
        ));
    };
    let mut parent = String::new();
    for dir in dirs {
        let next = if parent.is_empty() {
            (*dir).to_owned()
        } else {
            format!("{parent}/{dir}")
        };
        if let Err(e) = share.scope.create_dir(&next)
            && e.kind() != io::ErrorKind::AlreadyExists
        {
            return Err(e);
        }
        parent = next;
    }
    let (_final_name, file) = share.scope.create_unique_file(&parent, leaf)?;
    Ok(file)
}

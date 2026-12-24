//! Exercise the same private control pipes, HTTP endpoints, and LocalSend v2.1 APIs as the desktop app.
use rustls::{
    ClientConfig, ClientConnection, DigitallySignedStruct, Error as TlsError, SignatureScheme,
    StreamOwned,
    client::danger::{HandshakeSignatureValid, ServerCertVerified, ServerCertVerifier},
    crypto::CryptoProvider,
    pki_types::{CertificateDer, ServerName, UnixTime},
};
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    fs,
    io::{self, BufRead, BufReader, Cursor, Read, Write},
    net::{Ipv4Addr, SocketAddr, TcpListener, TcpStream},
    process::{Child, Command, Stdio},
    sync::{
        Arc, Mutex,
        mpsc::{self, Receiver},
    },
    thread,
    time::Duration,
};

const TIMEOUT: Duration = Duration::from_secs(10);

struct Host {
    child: Child,
    replies: Receiver<String>,
}

impl Host {
    fn start() -> Self {
        let mut child = Command::new(env!("CARGO_BIN_EXE_clutch-host"))
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        let stdout = child.stdout.take().unwrap();
        let (tx, replies) = mpsc::channel();
        thread::spawn(move || {
            for line in BufReader::new(stdout).lines().map_while(Result::ok) {
                if tx.send(line).is_err() {
                    break;
                }
            }
        });
        Self { child, replies }
    }

    fn send(&mut self, command: Value) -> Value {
        writeln!(self.child.stdin.as_mut().unwrap(), "{command}").unwrap();
        let reply = self
            .replies
            .recv_timeout(TIMEOUT)
            .expect("host did not reply");
        serde_json::from_str(&reply).unwrap()
    }

    fn execute(&mut self, command: Value) -> Value {
        let mut reply = self.send(command);
        assert_eq!(reply["ok"], true, "host error: {}", reply["error"]);
        reply["data"].take()
    }

    fn close_pipe(&mut self) {
        drop(self.child.stdin.take());
        assert_eq!(
            self.replies.recv_timeout(TIMEOUT),
            Err(mpsc::RecvTimeoutError::Disconnected)
        );
        assert!(self.child.wait().unwrap().success());
    }
}

impl Drop for Host {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

#[derive(Debug)]
struct AcceptSelfSigned(Arc<CryptoProvider>);

impl ServerCertVerifier for AcceptSelfSigned {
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

struct HttpResponse {
    status: u16,
    headers: Vec<(String, String)>,
    body: Vec<u8>,
}

impl HttpResponse {
    fn header(&self, name: &str) -> Option<&str> {
        self.headers
            .iter()
            .find(|(k, _)| k.eq_ignore_ascii_case(name))
            .map(|(_, v)| v.as_str())
    }
}

#[allow(deprecated)]
fn tls_request(addr: SocketAddr, method: &str, path: &str, body: &[u8]) -> (u16, Vec<u8>) {
    let provider = Arc::new(rustls::crypto::ring::default_provider());
    let cfg = Arc::new(
        ClientConfig::builder_with_provider(provider.clone())
            .with_safe_default_protocol_versions()
            .unwrap()
            .dangerous()
            .with_custom_certificate_verifier(Arc::new(AcceptSelfSigned(provider)))
            .with_no_client_auth(),
    );
    let tcp = TcpStream::connect_timeout(&addr, TIMEOUT).unwrap();
    tcp.set_read_timeout(Some(TIMEOUT)).unwrap();
    let conn = ClientConnection::new(cfg, ServerName::IpAddress(addr.ip().into())).unwrap();
    let mut tls = StreamOwned::new(conn, tcp);
    let len_hdr = format!("Content-Length: {}\r\n", body.len());
    write!(
        tls,
        "{method} {path} HTTP/1.1\r\nHost: {addr}\r\nConnection: close\r\n{len_hdr}\r\n"
    )
    .unwrap();
    if !body.is_empty() {
        tls.write_all(body).unwrap();
    }
    tls.flush().unwrap();
    let resp = read_http_response(tls, method);
    (resp.status, resp.body)
}

fn read_http_response<R: Read>(stream: R, method: &str) -> HttpResponse {
    let mut input = BufReader::new(stream);
    let mut line = String::new();
    input.read_line(&mut line).unwrap();
    let status = line.split_whitespace().nth(1).unwrap().parse().unwrap();
    let mut chunked = false;
    let mut headers = Vec::new();
    loop {
        line.clear();
        assert!(input.read_line(&mut line).unwrap() > 0);
        if line == "\r\n" {
            break;
        }
        if let Some((k, v)) = line.trim_end_matches(['\r', '\n']).split_once(':') {
            let k_trim = k.trim();
            let v_trim = v.trim();
            if k_trim.eq_ignore_ascii_case("transfer-encoding")
                && v_trim.eq_ignore_ascii_case("chunked")
            {
                chunked = true;
            }
            headers.push((k_trim.to_owned(), v_trim.to_owned()));
        }
    }
    let mut response = Vec::new();
    if chunked && method != "HEAD" {
        loop {
            line.clear();
            input.read_line(&mut line).unwrap();
            let size = u64::from_str_radix(line.trim(), 16).unwrap();
            if size == 0 {
                break;
            }
            assert_eq!(
                io::copy(&mut input.by_ref().take(size), &mut response).unwrap(),
                size
            );
            let mut crlf = [0; 2];
            input.read_exact(&mut crlf).unwrap();
            assert_eq!(crlf, *b"\r\n");
        }
    } else {
        let _ = input.read_to_end(&mut response);
    }
    HttpResponse {
        status,
        headers,
        body: response,
    }
}

fn endpoint(url: &str) -> (SocketAddr, &str) {
    let (addr, path) = url
        .strip_prefix("http://")
        .unwrap()
        .split_once('/')
        .unwrap();
    let addr: SocketAddr = addr.parse().unwrap();
    assert_eq!(addr.ip(), Ipv4Addr::LOCALHOST);
    (addr, path)
}

fn request_full(method: &str, url: &str, headers: &str, body: &[u8]) -> HttpResponse {
    let (addr, path) = endpoint(url);
    let mut tcp = TcpStream::connect_timeout(&addr, TIMEOUT).unwrap();
    tcp.set_read_timeout(Some(TIMEOUT)).unwrap();
    let length_header = if body.is_empty() {
        String::new()
    } else {
        format!("Content-Length: {}\r\n", body.len())
    };
    write!(
        tcp,
        "{method} /{path} HTTP/1.1\r\nHost: {addr}\r\nConnection: close\r\n{length_header}{headers}\r\n"
    )
    .unwrap();
    if !body.is_empty() {
        tcp.write_all(body).unwrap();
    }
    read_http_response(tcp, method)
}

fn request(method: &str, url: &str, headers: &str) -> (u16, Vec<u8>) {
    let resp = request_full(method, url, headers, b"");
    (resp.status, resp.body)
}

type ReceivedFiles = Arc<Mutex<HashMap<String, Vec<u8>>>>;

/// Minimal mock LocalSend v2.1 HTTP peer to test real outbound push (`probe` -> `prepare-upload` -> `upload`).
fn spawn_mock_localsend_peer() -> (SocketAddr, ReceivedFiles) {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).unwrap();
    let addr = listener.local_addr().unwrap();
    let received: Arc<Mutex<HashMap<String, Vec<u8>>>> = Arc::new(Mutex::new(HashMap::new()));
    let file_names: Arc<Mutex<HashMap<String, String>>> = Arc::new(Mutex::new(HashMap::new()));
    let received_bg = received.clone();

    thread::spawn(move || {
        for stream in listener.incoming().flatten() {
            let mut reader = BufReader::new(stream.try_clone().unwrap());
            let mut req_line = String::new();
            if reader.read_line(&mut req_line).unwrap_or(0) == 0 {
                continue;
            }
            let parts: Vec<&str> = req_line.split_whitespace().collect();
            if parts.len() < 2 {
                continue;
            }
            let target = parts[1].to_owned();
            let mut content_len = 0usize;
            let mut line = String::new();
            loop {
                line.clear();
                if reader.read_line(&mut line).unwrap_or(0) == 0 || line == "\r\n" {
                    break;
                }
                if let Some((k, v)) = line.split_once(':')
                    && k.trim().eq_ignore_ascii_case("content-length")
                {
                    content_len = v.trim().parse().unwrap_or(0);
                }
            }
            let mut body = vec![0u8; content_len];
            if content_len > 0 {
                let _ = reader.read_exact(&mut body);
            }

            let mut writer = stream;
            if target.starts_with("/api/localsend/v2/register") {
                let resp = json!({
                    "alias": "Mock iPhone",
                    "version": "2.1",
                    "deviceModel": "iPhone",
                    "deviceType": "mobile",
                    "fingerprint": "MOCKIPHONEFP1234",
                    "download": false
                })
                .to_string();
                let _ = write!(
                    writer,
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{resp}",
                    resp.len()
                );
            } else if target.starts_with("/api/localsend/v2/prepare-upload") {
                let parsed: Value = serde_json::from_slice(&body).unwrap();
                let mut tokens = HashMap::new();
                if let Some(files) = parsed["files"].as_object() {
                    let mut names = file_names.lock().unwrap();
                    for (fid, meta) in files {
                        names.insert(
                            fid.clone(),
                            meta["fileName"].as_str().unwrap_or(fid).to_owned(),
                        );
                        tokens.insert(fid.clone(), format!("tok-{fid}"));
                    }
                }
                let resp = json!({ "sessionId": "mock-sess-1", "files": tokens }).to_string();
                let _ = write!(
                    writer,
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{resp}",
                    resp.len()
                );
            } else if target.starts_with("/api/localsend/v2/upload") {
                let fid = target
                    .split_once('?')
                    .and_then(|(_, q)| q.split('&').find_map(|kv| kv.strip_prefix("fileId=")))
                    .unwrap_or("unknown");
                let fname = file_names
                    .lock()
                    .unwrap()
                    .get(fid)
                    .cloned()
                    .unwrap_or_else(|| fid.to_owned());
                received_bg.lock().unwrap().insert(fname, body);
                let _ = write!(
                    writer,
                    "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                );
            }
        }
    });
    (addr, received)
}

#[test]
fn protected_folder_pin_cookie_throttle_and_localsend_stop_together() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("notes & plans.txt");
    fs::write(&file, b"Clutch").unwrap();
    let mut host = Host::start();

    // Session info reports a dictionary-based random device name ending with "Clutch".
    let session_info = host.execute(json!({"op": "sessionInfo"}));
    let device_name = session_info["deviceName"].as_str().unwrap();
    let parts: Vec<&str> = device_name.split(' ').collect();
    assert_eq!(parts.len(), 3, "unexpected device name: {device_name}");
    assert_eq!(parts[2], "Clutch");

    // Synchronize a Spanish locale for the web UI and verify it renders.
    host.execute(json!({
        "op": "setLocale",
        "lang": "es",
        "strings": {
            "Web.PinHeading": "PIN requerido",
            "Web.PinSubmit": "Desbloquear",
            "Web.DownloadZip": "Descargar ZIP"
        }
    }));

    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":0,
        "access":"read", "protect":true, "localSend":true, "confirmDrive":false
    });
    assert_eq!(host.send(create.clone())["ok"], false);
    create["minutes"] = json!(10081);
    assert_eq!(host.send(create.clone())["ok"], false);
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    create["minutes"] = json!(15);
    let share = host.execute(create);
    let url = share["url"].as_str().unwrap();
    let ls_addr: SocketAddr = share["localSendAddr"].as_str().unwrap().parse().unwrap();
    let pin = share["pin"].as_str().unwrap();
    assert_eq!(share["localSend"], true);
    assert_eq!(share["localSendAlias"].as_str().unwrap(), device_name);
    assert_eq!(pin.len(), 8);
    assert!(pin.bytes().all(|b| b.is_ascii_digit()));
    assert!(share.get("username").is_none());
    assert!(share.get("password").is_none());

    // LocalSend v2.1 HTTPS server endpoints: /info, PIN-gated /prepare-download, and /download.
    let (status, info_bytes) = tls_request(ls_addr, "GET", "/api/localsend/v2/info", b"");
    assert_eq!(status, 200);
    let info: Value = serde_json::from_slice(&info_bytes).unwrap();
    assert_eq!(info["alias"], device_name);
    assert_eq!(info["version"], "2.1");
    assert_eq!(info["download"], true);
    assert_eq!(info["fingerprint"].as_str().unwrap().len(), 64);

    assert_eq!(
        tls_request(ls_addr, "POST", "/api/localsend/v2/prepare-download", b"").0,
        401
    );
    let (status, dl_prep_bytes) = tls_request(
        ls_addr,
        "POST",
        &format!("/api/localsend/v2/prepare-download?pin={pin}"),
        b"",
    );
    assert_eq!(status, 200);
    let dl_prep: Value = serde_json::from_slice(&dl_prep_bytes).unwrap();
    let sid = dl_prep["sessionId"].as_str().unwrap();
    let (status, dl_bytes) = tls_request(
        ls_addr,
        "GET",
        &format!("/api/localsend/v2/download?sessionId={sid}&fileId=f0"),
        b"",
    );
    assert_eq!(status, 200);
    assert_eq!(dl_bytes, b"Clutch");

    // Browser endpoints show localized zero-JS HTML PIN gate until unlocked with HttpOnly cookie.
    let gate = request_full("GET", url, "", b"");
    assert_eq!(gate.status, 401);
    assert!(gate.header("www-authenticate").is_none());
    let gate_html = String::from_utf8(gate.body).unwrap();
    assert!(gate_html.contains(r#"<html lang="es">"#));
    assert!(gate_html.contains("PIN requerido"));
    assert!(gate_html.contains("Desbloquear"));

    // Unlock using formatted PIN with space (`XXXX XXXX`) works and sets HttpOnly cookie.
    let unlock_url = format!("{url}unlock");
    let spaced_pin = format!("{}%20{}", &pin[..4], &pin[4..]);
    let unlock_body = format!("pin={spaced_pin}");
    let unlock = request_full(
        "POST",
        &unlock_url,
        "Content-Type: application/x-www-form-urlencoded\r\n",
        unlock_body.as_bytes(),
    );
    assert_eq!(unlock.status, 303);
    let set_cookie = unlock.header("set-cookie").unwrap();
    assert!(set_cookie.contains("HttpOnly"));
    assert!(set_cookie.contains("SameSite=Lax"));
    let cookie_pair = set_cookie.split(';').next().unwrap();
    let cookie_hdr = format!("Cookie: {cookie_pair}\r\n");

    let item = "notes%20%26%20plans.txt";
    let download = format!("{url}download?path={item}");
    let preview = format!("{url}preview?path={item}");
    assert_eq!(request("GET", &download, "").0, 401);
    let (status, page_bytes) = request("GET", url, &cookie_hdr);
    assert_eq!(status, 200);
    assert!(
        String::from_utf8(page_bytes)
            .unwrap()
            .contains("Descargar ZIP")
    );
    assert_eq!(
        request("GET", &preview, &cookie_hdr),
        (200, b"Clutch".to_vec())
    );
    let range = format!("{cookie_hdr}Range: bytes=1-3\r\n");
    assert_eq!(request("GET", &download, &range), (206, b"lut".to_vec()));
    assert_eq!(
        request("GET", &format!("{url}zip?path="), &cookie_hdr).0,
        200
    );

    // Wrong PIN attempts are throttled and lock out with 429 on the 5th consecutive failure.
    let wrong_pin = if pin == "00000000" {
        "11111111"
    } else {
        "00000000"
    };
    let wrong_body = format!("pin={wrong_pin}");
    for attempt in 1..=5 {
        let resp = request_full(
            "POST",
            &unlock_url,
            "Content-Type: application/x-www-form-urlencoded\r\n",
            wrong_body.as_bytes(),
        );
        let expected_status = if attempt < 5 { 401 } else { 429 };
        assert_eq!(resp.status, expected_status, "attempt {attempt}");
    }
    let locked_resp = request_full(
        "POST",
        &unlock_url,
        "Content-Type: application/x-www-form-urlencoded\r\n",
        unlock_body.as_bytes(),
    );
    assert_eq!(locked_resp.status, 429);

    // Stopping the share closes BOTH the HTTP and LocalSend HTTPS listeners.
    host.execute(json!({"op":"stop","id":share["id"]}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    let http_addr = endpoint(url).0;
    let mut http_closed = false;
    let mut ls_closed = false;
    for _ in 0..40 {
        http_closed |= TcpStream::connect_timeout(&http_addr, Duration::from_millis(200)).is_err();
        ls_closed |= TcpStream::connect_timeout(&ls_addr, Duration::from_millis(200)).is_err();
        if http_closed && ls_closed {
            return;
        }
        thread::sleep(Duration::from_millis(25));
    }
    panic!(
        "listeners still accepting after stop (http_closed={http_closed}, ls_closed={ls_closed})"
    );
}

#[test]
fn localsend_push_receive_and_batch_work_cleanly() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("hello.txt");
    let second = dir.path().join("world.txt");
    fs::write(&file, b"hello").unwrap();
    fs::write(&second, b"world").unwrap();
    let mut host = Host::start();

    let session_name = host.execute(json!({"op": "sessionInfo"}))["deviceName"]
        .as_str()
        .unwrap()
        .to_owned();

    // 1. Outbound LocalSend push (PC -> mock LocalSend peer).
    let (peer_addr, received) = spawn_mock_localsend_peer();
    let rw = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":15,
        "access":"readwrite", "protect":false, "localSend":true, "confirmDrive":false
    }));
    let share_id = rw["id"].as_str().unwrap();
    let rw_url = rw["url"].as_str().unwrap();
    let ls_addr: SocketAddr = rw["localSendAddr"].as_str().unwrap().parse().unwrap();
    assert_eq!(rw["localSendAlias"].as_str().unwrap(), session_name);

    let probed = host.execute(json!({
        "op":"localSendProbe", "id":share_id, "ip":"127.0.0.1", "port":peer_addr.port()
    }));
    assert_eq!(probed["alias"], "Mock iPhone");
    assert_eq!(probed["fingerprint"], "MOCKIPHONEFP1234");

    let snap = host.execute(json!({"op":"localSendDevices", "id":share_id, "refresh":false}));
    assert_eq!(snap["devices"].as_array().unwrap().len(), 1);

    host.execute(json!({
        "op":"localSendSend", "id":share_id, "fingerprint":"MOCKIPHONEFP1234"
    }));
    let mut done = false;
    for _ in 0..50 {
        let s = host.execute(json!({"op":"localSendDevices", "id":share_id, "refresh":false}));
        if s["transfer"]["status"] == "completed" {
            assert_eq!(s["transfer"]["filesSent"], 2);
            done = true;
            break;
        }
        thread::sleep(Duration::from_millis(50));
    }
    assert!(done, "LocalSend push transfer did not complete in time");
    {
        let map = received.lock().unwrap();
        assert_eq!(map.get("hello.txt").map(Vec::as_slice), Some(&b"hello"[..]));
        assert_eq!(map.get("world.txt").map(Vec::as_slice), Some(&b"world"[..]));
    }

    // 2. Inbound LocalSend receive (phone -> Clutch Read & write folder).
    let incoming_req = json!({
        "info": {
            "alias": "iPhone",
            "version": "2.1",
            "deviceModel": "iPhone",
            "deviceType": "mobile",
            "fingerprint": "IPHONEINBOUND999"
        },
        "files": {
            "f1": {
                "id": "f1",
                "fileName": "from-phone/photo.txt",
                "size": 11,
                "fileType": "text/plain"
            }
        }
    })
    .to_string();
    let (status, prep_body) = tls_request(
        ls_addr,
        "POST",
        "/api/localsend/v2/prepare-upload",
        incoming_req.as_bytes(),
    );
    assert_eq!(status, 200);
    let prep: Value = serde_json::from_slice(&prep_body).unwrap();
    let in_sid = prep["sessionId"].as_str().unwrap();
    let in_tok = prep["files"]["f1"].as_str().unwrap();
    let (status, _) = tls_request(
        ls_addr,
        "POST",
        &format!("/api/localsend/v2/upload?sessionId={in_sid}&fileId=f1&token={in_tok}"),
        b"from-iphone",
    );
    assert_eq!(status, 200);
    assert_eq!(
        fs::read(dir.path().join("from-phone/photo.txt")).unwrap(),
        b"from-iphone"
    );

    // 3. Browser ZIP & multipart upload still work alongside LocalSend.
    let (status, bytes) = request("GET", &format!("{rw_url}zip?path="), "");
    assert_eq!(status, 200);
    let mut zip = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
    let mut contents = String::new();
    let member = format!("{}/hello.txt", rw["name"].as_str().unwrap());
    zip.by_name(&member)
        .unwrap()
        .read_to_string(&mut contents)
        .unwrap();
    assert_eq!(contents, "hello");

    // 4. Batch virtual bundle AND single file both support LocalSend and share the same session device name.
    let batch = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "paths":[&file, &second], "minutes":15,
        "access":"read", "protect":false, "localSend":true, "confirmDrive":false
    }));
    assert_eq!(batch["bundle"], true);
    assert_eq!(batch["localSend"], true);
    assert_eq!(batch["localSendAlias"].as_str().unwrap(), session_name);

    let single = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "path":&file, "minutes":15,
        "access":"read", "protect":false, "localSend":true, "confirmDrive":false
    }));
    assert_eq!(single["localSend"], true);
    assert_eq!(single["localSendAlias"].as_str().unwrap(), session_name);

    host.execute(json!({"op":"stopAll"}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    host.close_pipe();
}

#[test]
fn device_name_can_be_customized_randomized_and_live_updated() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    fs::write(dir.path().join("note.txt"), b"hi").unwrap();
    let mut host = Host::start();

    let initial = host.execute(json!({"op": "sessionInfo"}))["deviceName"]
        .as_str()
        .unwrap()
        .to_owned();

    // Reject blank and overly long device names without changing state.
    assert_eq!(
        host.send(json!({"op": "setDeviceName", "name": "   \t\n  "}))["ok"],
        false
    );
    assert_eq!(
        host.send(json!({"op": "setDeviceName", "name": "x".repeat(65)}))["ok"],
        false
    );
    assert_eq!(
        host.execute(json!({"op": "sessionInfo"}))["deviceName"]
            .as_str()
            .unwrap(),
        initial
    );

    // Create an active LocalSend share, then rename live and verify immediate propagation.
    let share = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":15,
        "access":"read", "protect":false, "localSend":true, "confirmDrive":false
    }));
    let share_id = share["id"].as_str().unwrap();
    let ls_addr: SocketAddr = share["localSendAddr"].as_str().unwrap().parse().unwrap();

    let updated = host.execute(json!({
        "op": "setDeviceName",
        "name": "  Studio\tWorkstation  "
    }));
    assert_eq!(updated["deviceName"], "Studio Workstation");
    assert_eq!(
        host.execute(json!({"op": "sessionInfo"}))["deviceName"],
        "Studio Workstation"
    );

    let (status, info_bytes) = tls_request(ls_addr, "GET", "/api/localsend/v2/info", b"");
    assert_eq!(status, 200);
    let info: Value = serde_json::from_slice(&info_bytes).unwrap();
    assert_eq!(info["alias"], "Studio Workstation");

    let snap = host.execute(json!({"op": "localSendDevices", "id": share_id, "refresh": false}));
    assert_eq!(snap["alias"], "Studio Workstation");

    let list = host.execute(json!({"op": "list"}));
    assert_eq!(list[0]["localSendAlias"], "Studio Workstation");

    // Randomize device name produces a distinct dictionary name ending with "Clutch" and updates live.
    let randomized = host.execute(json!({"op": "randomizeDeviceName"}))["deviceName"]
        .as_str()
        .unwrap()
        .to_owned();
    assert_ne!(randomized, "Studio Workstation");
    let parts: Vec<&str> = randomized.split(' ').collect();
    assert_eq!(parts.len(), 3, "unexpected randomized name: {randomized}");
    assert_eq!(parts[2], "Clutch");

    let (status, info_bytes2) = tls_request(ls_addr, "GET", "/api/localsend/v2/info", b"");
    assert_eq!(status, 200);
    let info2: Value = serde_json::from_slice(&info_bytes2).unwrap();
    assert_eq!(info2["alias"], randomized);

    let randomized2 = host.execute(json!({"op": "randomizeDeviceName"}))["deviceName"]
        .as_str()
        .unwrap()
        .to_owned();
    assert_ne!(randomized2, randomized);

    host.execute(json!({"op":"stopAll"}));
    host.close_pipe();
}

//! Exercise the same private control pipes and public HTTP endpoints as the desktop app.
use base64::{Engine, engine::general_purpose::STANDARD};
use serde_json::{Value, json};
use std::{
    fs,
    io::{self, BufRead, BufReader, Cursor, Read, Write},
    net::{Ipv4Addr, SocketAddr, TcpStream},
    process::{Child, Command, Stdio},
    sync::mpsc::{self, Receiver},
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
        // Reap the real server even if an assertion panics with shares open.
        let _ = self.child.kill();
        let _ = self.child.wait();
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

fn request_full(method: &str, url: &str, headers: &str, body: &[u8]) -> (u16, String, Vec<u8>) {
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
    let mut input = BufReader::new(tcp);
    let mut line = String::new();
    input.read_line(&mut line).unwrap();
    let status = line.split_whitespace().nth(1).unwrap().parse().unwrap();
    let mut chunked = false;
    let mut raw_headers = String::new();
    loop {
        line.clear();
        assert!(input.read_line(&mut line).unwrap() > 0);
        if line == "\r\n" {
            break;
        }
        chunked |= line
            .trim()
            .eq_ignore_ascii_case("transfer-encoding: chunked");
        raw_headers.push_str(&line);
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
        input.read_to_end(&mut response).unwrap();
    }
    (status, raw_headers, response)
}

fn request_with_body(method: &str, url: &str, headers: &str, body: &[u8]) -> (u16, Vec<u8>) {
    let (status, _, body) = request_full(method, url, headers, body);
    (status, body)
}

fn request(method: &str, url: &str, headers: &str) -> (u16, Vec<u8>) {
    request_with_body(method, url, headers, b"")
}

fn smb_endpoint(url: &str) -> SocketAddr {
    let addr: SocketAddr = url.strip_prefix("smb://").unwrap().parse().unwrap();
    assert_eq!(addr.ip(), Ipv4Addr::LOCALHOST);
    addr
}

fn smb2_negotiate(addr: SocketAddr) -> (u32, u16) {
    let mut tcp = TcpStream::connect_timeout(&addr, TIMEOUT).unwrap();
    tcp.set_read_timeout(Some(TIMEOUT)).unwrap();
    let mut packet = Vec::with_capacity(4 + 64 + 40);
    let body_len = (64 + 40) as u32;
    packet.extend_from_slice(&body_len.to_be_bytes());
    // 64-byte SMB2 header (NEGOTIATE = 0x0000)
    let mut hdr = [0u8; 64];
    hdr[0..4].copy_from_slice(b"\xfeSMB");
    hdr[4..6].copy_from_slice(&64u16.to_le_bytes());
    hdr[14..16].copy_from_slice(&1u16.to_le_bytes());
    packet.extend_from_slice(&hdr);
    // 36-byte SMB2 NEGOTIATE request + 2 dialects (0x0202, 0x0210)
    let mut neg = [0u8; 40];
    neg[0..2].copy_from_slice(&36u16.to_le_bytes());
    neg[2..4].copy_from_slice(&2u16.to_le_bytes());
    neg[4..6].copy_from_slice(&1u16.to_le_bytes());
    neg[12..28].fill(0x42);
    neg[36..38].copy_from_slice(&0x0202u16.to_le_bytes());
    neg[38..40].copy_from_slice(&0x0210u16.to_le_bytes());
    packet.extend_from_slice(&neg);
    tcp.write_all(&packet).unwrap();

    let mut nb = [0u8; 4];
    tcp.read_exact(&mut nb).unwrap();
    assert_eq!(nb[0], 0);
    let resp_len = u32::from_be_bytes([0, nb[1], nb[2], nb[3]]) as usize;
    assert!(resp_len >= 64 + 65);
    let mut resp = vec![0u8; resp_len];
    tcp.read_exact(&mut resp).unwrap();
    assert_eq!(&resp[0..4], b"\xfeSMB");
    let status = u32::from_le_bytes(resp[8..12].try_into().unwrap());
    let dialect = u16::from_le_bytes(resp[68..70].try_into().unwrap());
    (status, dialect)
}

#[test]
fn protected_folder_and_smb_stop_together() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("notes & plans.txt");
    fs::write(&file, b"Clutch").unwrap();
    let mut host = Host::start();
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":0,
        "access":"read", "protect":true, "smb":true, "confirmDrive":false
    });
    assert_eq!(host.send(create.clone())["ok"], false);
    create["minutes"] = json!(10081);
    assert_eq!(host.send(create.clone())["ok"], false);
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    create["minutes"] = json!(15);
    let share = host.execute(create);
    let url = share["url"].as_str().unwrap();
    let smb_url = share["smbUrl"].as_str().unwrap();
    let smb_share = share["smbShare"].as_str().unwrap();
    let username = share["username"].as_str().unwrap();
    let password = share["password"].as_str().unwrap();
    assert_eq!(username, "clutch");
    assert!(!password.is_empty());
    assert!(!smb_share.is_empty());

    let smb_addr = smb_endpoint(smb_url);
    assert_ne!(endpoint(url).0, smb_addr);
    assert_eq!(smb2_negotiate(smb_addr), (0, 0x0210));

    let basic = STANDARD.encode(format!("{username}:{password}"));
    let auth = format!("Authorization: Basic {basic}\r\n");
    let any_user = STANDARD.encode(format!("Guest:{password}"));
    let any_auth = format!("Authorization: basic {any_user}\r\n");
    let item = "notes%20%26%20plans.txt";
    let download = format!("{url}download?path={item}");
    let preview = format!("{url}preview?path={item}");

    assert_eq!(request("GET", url, "").0, 401);
    assert_eq!(request("GET", &download, "").0, 401);
    let wrong = STANDARD.encode(format!("{username}:incorrect"));
    assert_eq!(
        request("GET", url, &format!("Authorization: Basic {wrong}\r\n")).0,
        401
    );
    assert_eq!(request("GET", url, &auth).0, 200);
    assert_eq!(request("GET", url, &any_auth).0, 200);
    assert_eq!(request("HEAD", &download, &auth), (200, vec![]));
    assert_eq!(request("GET", &preview, &auth), (200, b"Clutch".to_vec()));
    let range = format!("{auth}Range: bytes=1-3\r\n");
    assert_eq!(request("GET", &download, &range), (206, b"lut".to_vec()));
    assert_eq!(request("GET", &format!("{url}zip?path="), &auth).0, 200);
    assert_eq!(fs::read(file).unwrap(), b"Clutch");

    assert_eq!(host.execute(json!({"op":"list"}))[0]["id"], share["id"]);
    let code = host.execute(json!({"op":"qr","id":share["id"]}));
    let width = code["width"].as_u64().unwrap() as usize;
    assert_eq!(code["cells"].as_str().unwrap().len(), width * width);
    host.execute(json!({"op":"stop","id":share["id"]}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));

    let http_addr = endpoint(url).0;
    let mut http_closed = false;
    let mut smb_closed = false;
    for _ in 0..40 {
        http_closed |= TcpStream::connect_timeout(&http_addr, Duration::from_millis(200)).is_err();
        smb_closed |= TcpStream::connect_timeout(&smb_addr, Duration::from_millis(200)).is_err();
        if http_closed && smb_closed {
            return;
        }
        thread::sleep(Duration::from_millis(25));
    }
    panic!(
        "listeners still accepting connections after stop (http_closed={http_closed}, smb_closed={smb_closed})"
    );
}

#[test]
fn read_and_readwrite_and_batch_links_work_cleanly() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("hello.txt");
    let second = dir.path().join("world.txt");
    fs::write(&file, b"hello").unwrap();
    fs::write(&second, b"world").unwrap();
    let mut host = Host::start();

    // Unprotected Read folder with SMB works cleanly alongside browser downloads and ZIPs.
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":15,
        "access":"read", "protect":false, "smb":true, "confirmDrive":false
    });
    let readonly = host.execute(create.clone());
    let read_url = readonly["url"].as_str().unwrap();
    let read_smb = readonly["smbUrl"].as_str().unwrap();
    assert!(readonly["password"].is_null());
    assert_eq!(smb2_negotiate(smb_endpoint(read_smb)), (0, 0x0210));
    assert_eq!(request("GET", read_url, "").0, 200);
    assert_eq!(
        request_with_body(
            "POST",
            &format!("{read_url}mkdir?path="),
            "Content-Type: application/x-www-form-urlencoded\r\n",
            b"name=nope"
        )
        .0,
        403
    );

    let (status, bytes) = request("GET", &format!("{read_url}zip?path="), "");
    assert_eq!(status, 200);
    let mut zip = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
    let mut contents = String::new();
    let member = format!("{}/hello.txt", readonly["name"].as_str().unwrap());
    zip.by_name(&member)
        .unwrap()
        .read_to_string(&mut contents)
        .unwrap();
    assert_eq!(contents, "hello");

    // ReadWrite folder allows browser upload/mkdir/delete and SMB.
    create["access"] = json!("readwrite");
    let rw = host.execute(create.clone());
    let rw_url = rw["url"].as_str().unwrap();
    let rw_smb = rw["smbUrl"].as_str().unwrap();
    assert_ne!(rw_url, read_url);
    assert_ne!(rw_smb, read_smb);
    assert_eq!(smb2_negotiate(smb_endpoint(rw_smb)), (0, 0x0210));

    // Browser multipart upload & mkdir & delete.
    let multipart = b"--bnd\r\nContent-Disposition: form-data; name=\"file\"; filename=\"up.txt\"\r\nContent-Type: text/plain\r\n\r\nuploaded-bytes\r\n--bnd--\r\n";
    assert_eq!(
        request_with_body(
            "POST",
            &format!("{rw_url}upload?path="),
            "Content-Type: multipart/form-data; boundary=bnd\r\n",
            multipart
        )
        .0,
        303
    );
    assert_eq!(
        fs::read(dir.path().join("up.txt")).unwrap(),
        b"uploaded-bytes"
    );
    assert_eq!(
        request_with_body(
            "POST",
            &format!("{rw_url}mkdir?path="),
            "Content-Type: application/x-www-form-urlencoded\r\n",
            b"name=created"
        )
        .0,
        303
    );
    assert!(dir.path().join("created").is_dir());
    assert_eq!(
        request_with_body(
            "POST",
            &format!("{rw_url}delete?path="),
            "Content-Type: application/x-www-form-urlencoded\r\n",
            b"item=created"
        )
        .0,
        303
    );
    assert!(!dir.path().join("created").exists());

    // Batch virtual bundle share of multiple files rejects SMB and works via browser.
    assert_eq!(
        host.send(json!({
            "op":"create", "ip":"127.0.0.1", "paths":[&file, &second], "minutes":15,
            "access":"read", "protect":false, "smb":true, "confirmDrive":false
        }))["ok"],
        false
    );
    let batch = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "paths":[&file, &second], "minutes":15,
        "access":"read", "protect":false, "smb":false, "confirmDrive":false
    }));
    assert_eq!(batch["bundle"], true);
    assert_eq!(batch["count"], 2);
    assert!(batch["smbUrl"].is_null());
    let batch_url = batch["url"].as_str().unwrap();
    assert_eq!(
        request("GET", &format!("{batch_url}download?path=world.txt"), ""),
        (200, b"world".to_vec())
    );

    // Single files only allow Read (no ReadWrite or SMB).
    create["path"] = json!(file);
    create["access"] = json!("readwrite");
    create["smb"] = json!(false);
    assert_eq!(host.send(create.clone())["ok"], false);
    create["access"] = json!("read");
    create["smb"] = json!(true);
    assert_eq!(host.send(create.clone())["ok"], false);
    create["smb"] = json!(false);
    let single = host.execute(create);
    let direct = format!("{}download?path=", single["url"].as_str().unwrap());
    assert_eq!(request("GET", &direct, ""), (200, b"hello".to_vec()));
    host.execute(json!({"op":"stopAll"}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    host.close_pipe();
}

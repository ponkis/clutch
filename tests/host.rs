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

#[test]
fn protected_folder_and_webdav_stop_together() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("notes & plans.txt");
    fs::write(&file, b"Clutch").unwrap();
    let mut host = Host::start();
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":0,
        "access":"read", "protect":true, "dav":true, "confirmDrive":false
    });
    assert_eq!(host.send(create.clone())["ok"], false);
    create["minutes"] = json!(10081);
    assert_eq!(host.send(create.clone())["ok"], false);
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    create["minutes"] = json!(15);
    let share = host.execute(create);
    let url = share["url"].as_str().unwrap();
    let dav = share["davUrl"].as_str().unwrap();
    let pin = share["password"].as_str().unwrap();
    assert_eq!(pin.len(), 6);
    assert!(pin.chars().all(|c| c.is_ascii_digit()));
    // Clean, short root WebDAV URL directly on the ephemeral port.
    assert!(dav.ends_with('/') && !dav.contains("/s/"));

    let basic = STANDARD.encode(format!("clutch:{pin}"));
    let auth = format!("Authorization: Basic {basic}\r\n");
    // Any username (even capitalized Guest or blank) with spaced PIN works.
    let spaced_pin = format!("{} {}", &pin[..3], &pin[3..]);
    let any_user = STANDARD.encode(format!("Guest:{spaced_pin}"));
    let any_auth = format!("Authorization: basic {any_user}\r\n");
    let item = "notes%20%26%20plans.txt";
    let download = format!("{url}download?path={item}");
    let preview = format!("{url}preview?path={item}");

    // Unauthenticated browser GET shows the Clutch PIN form (401 HTML, no Basic prompt).
    let (pin_status, pin_html) = request("GET", url, "");
    assert_eq!(pin_status, 401);
    assert!(String::from_utf8(pin_html).unwrap().contains("6-digit PIN"));
    assert_eq!(request("GET", &download, "").0, 401);

    // Unlocking via the browser PIN form issues a session cookie.
    let (unlock_status, unlock_headers, _) = request_full(
        "POST",
        &format!("{url}unlock"),
        "Content-Type: application/x-www-form-urlencoded\r\n",
        format!("pin={pin}&next=").as_bytes(),
    );
    assert_eq!(unlock_status, 303);
    let set_cookie = unlock_headers
        .lines()
        .find(|l| l.to_ascii_lowercase().starts_with("set-cookie:"))
        .unwrap();
    let cookie_pair = set_cookie
        .split_once(':')
        .unwrap()
        .1
        .trim()
        .split(';')
        .next()
        .unwrap();
    let cookie_header = format!("Cookie: {cookie_pair}\r\n");
    assert_eq!(request("GET", url, &cookie_header).0, 200);
    assert_eq!(
        request("GET", &preview, &cookie_header),
        (200, b"Clutch".to_vec())
    );

    let wrong = STANDARD.encode("clutch:000000");
    if pin != "000000" {
        assert_eq!(
            request(
                "GET",
                &download,
                &format!("Authorization: Basic {wrong}\r\n")
            )
            .0,
            401
        );
    }
    assert_eq!(request("GET", url, &auth).0, 200);
    assert_eq!(request("GET", url, &any_auth).0, 200);
    assert_eq!(request("HEAD", &download, &auth), (200, vec![]));
    let range = format!("{auth}Range: bytes=1-3\r\n");
    assert_eq!(request("GET", &download, &range), (206, b"lut".to_vec()));
    assert_eq!(request("GET", &format!("{url}zip?path="), &auth).0, 200);

    // Protected WebDAV challenges OPTIONS and PROPFIND when unauthenticated.
    assert_eq!(request("OPTIONS", dav, "").0, 401);
    assert_eq!(request("PROPFIND", dav, "Depth: 1\r\n").0, 401);
    assert_eq!(request("OPTIONS", dav, &auth).0, 200);
    assert_eq!(
        request("PROPFIND", dav, &format!("{auth}Depth: infinity\r\n")).0,
        403
    );
    let xml_probe = br#"<?xml version="1.0"?><D:propfind xmlns:D="DAV:"><D:allprop/></D:propfind>"#;
    let (status, xml) = request_with_body(
        "PROPFIND",
        dav,
        &format!("{any_auth}Depth: 1\r\n"),
        xml_probe,
    );
    assert_eq!(status, 207);
    let xml_str = String::from_utf8(xml).unwrap();
    assert!(xml_str.contains("<D:href>/</D:href>"));
    assert!(xml_str.contains(&format!("/{item}")));
    let dav_file = format!("{dav}{item}");
    assert_eq!(request("GET", &dav_file, &auth), (200, b"Clutch".to_vec()));
    assert_eq!(request("DELETE", &dav_file, &auth).0, 405);
    assert_eq!(request_with_body("PUT", &dav_file, &auth, b"nope").0, 405);
    assert_eq!(fs::read(file).unwrap(), b"Clutch");

    assert_eq!(host.execute(json!({"op":"list"}))[0]["id"], share["id"]);
    let code = host.execute(json!({"op":"qr","id":share["id"]}));
    let width = code["width"].as_u64().unwrap() as usize;
    assert_eq!(code["cells"].as_str().unwrap().len(), width * width);
    host.execute(json!({"op":"stop","id":share["id"]}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    assert_eq!(endpoint(url).0, endpoint(dav).0);
    for _ in 0..20 {
        if TcpStream::connect_timeout(&endpoint(url).0, TIMEOUT).is_err() {
            return;
        }
        thread::sleep(Duration::from_millis(10));
    }
    panic!("listener still accepting connections after stop");
}

#[test]
fn read_and_readwrite_and_batch_links_work_cleanly() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("hello.txt");
    let second = dir.path().join("world.txt");
    fs::write(&file, b"hello").unwrap();
    fs::write(&second, b"world").unwrap();
    let mut host = Host::start();

    // Unprotected Read folder with short root WebDAV works passwordlessly (Guest).
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":15,
        "access":"read", "protect":false, "dav":true, "confirmDrive":false
    });
    let readonly = host.execute(create.clone());
    let read_url = readonly["url"].as_str().unwrap();
    let read_dav = readonly["davUrl"].as_str().unwrap();
    assert!(readonly["password"].is_null());
    assert!(read_dav.ends_with('/') && !read_dav.contains("/s/"));
    assert_eq!(request("GET", read_url, "").0, 200);
    assert_eq!(request("PROPFIND", read_dav, "Depth: 1\r\n").0, 207);
    assert_eq!(
        request_with_body("PUT", &format!("{read_dav}new.txt"), "", b"blocked").0,
        405
    );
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

    // ReadWrite folder allows WebDAV PUT/MKCOL/MOVE/LOCK/DELETE and browser upload/mkdir/delete.
    create["access"] = json!("readwrite");
    let rw = host.execute(create.clone());
    let rw_url = rw["url"].as_str().unwrap();
    let rw_dav = rw["davUrl"].as_str().unwrap();
    assert_ne!(rw_url, read_url);

    assert_eq!(request("MKCOL", &format!("{rw_dav}sub"), "").0, 201);
    assert_eq!(
        request_with_body("PUT", &format!("{rw_dav}sub/item.txt"), "", b"written").0,
        201
    );
    assert_eq!(
        request("GET", &format!("{rw_dav}sub/item.txt"), ""),
        (200, b"written".to_vec())
    );
    assert_eq!(request("LOCK", &format!("{rw_dav}sub/item.txt"), "").0, 200);
    assert_eq!(
        request(
            "MOVE",
            &format!("{rw_dav}sub/item.txt"),
            &format!("Destination: {rw_dav}sub/moved.txt\r\n")
        )
        .0,
        201
    );
    assert_eq!(request("DELETE", &format!("{rw_dav}sub"), "").0, 204);
    assert!(!dir.path().join("sub").exists());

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

    // Batch virtual bundle share of multiple files.
    let batch = host.execute(json!({
        "op":"create", "ip":"127.0.0.1", "paths":[&file, &second], "minutes":15,
        "access":"read", "protect":false, "dav":true, "confirmDrive":false
    }));
    assert_eq!(batch["bundle"], true);
    assert_eq!(batch["count"], 2);
    let batch_url = batch["url"].as_str().unwrap();
    assert_eq!(
        request("GET", &format!("{batch_url}download?path=world.txt"), ""),
        (200, b"world".to_vec())
    );

    // Single files only allow Read (no ReadWrite or WebDAV).
    create["path"] = json!(file);
    create["access"] = json!("readwrite");
    create["dav"] = json!(false);
    assert_eq!(host.send(create.clone())["ok"], false);
    create["access"] = json!("read");
    let single = host.execute(create);
    let direct = format!("{}download?path=", single["url"].as_str().unwrap());
    assert_eq!(request("GET", &direct, ""), (200, b"hello".to_vec()));
    host.execute(json!({"op":"stopAll"}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    host.close_pipe();
}

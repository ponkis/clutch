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

fn request(method: &str, url: &str, headers: &str) -> (u16, Vec<u8>) {
    let (addr, path) = endpoint(url);
    let mut tcp = TcpStream::connect_timeout(&addr, TIMEOUT).unwrap();
    tcp.set_read_timeout(Some(TIMEOUT)).unwrap();
    write!(
        tcp,
        "{method} /{path} HTTP/1.1\r\nHost: {addr}\r\nConnection: close\r\n{headers}\r\n"
    )
    .unwrap();
    let mut input = BufReader::new(tcp);
    let mut line = String::new();
    input.read_line(&mut line).unwrap();
    let status = line.split_whitespace().nth(1).unwrap().parse().unwrap();
    let mut chunked = false;
    loop {
        line.clear();
        assert!(input.read_line(&mut line).unwrap() > 0);
        if line == "\r\n" {
            break;
        }
        chunked |= line
            .trim()
            .eq_ignore_ascii_case("transfer-encoding: chunked");
    }

    let mut body = Vec::new();
    if chunked && method != "HEAD" {
        loop {
            line.clear();
            input.read_line(&mut line).unwrap();
            let size = u64::from_str_radix(line.trim(), 16).unwrap();
            if size == 0 {
                break;
            }
            assert_eq!(
                io::copy(&mut input.by_ref().take(size), &mut body).unwrap(),
                size
            );
            let mut crlf = [0; 2];
            input.read_exact(&mut crlf).unwrap();
            assert_eq!(crlf, *b"\r\n");
        }
    } else {
        input.read_to_end(&mut body).unwrap();
    }
    (status, body)
}

#[test]
fn protected_folder_and_webdav_stop_together() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("notes & plans.txt");
    fs::write(&file, b"Clutch").unwrap();
    let mut host = Host::start();
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":0,
        "access":"download", "protect":true, "dav":true, "confirmDrive":false
    });
    assert_eq!(host.send(create.clone())["ok"], false);
    create["minutes"] = json!(10081);
    assert_eq!(host.send(create.clone())["ok"], false);
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    create["minutes"] = json!(15);
    let share = host.execute(create);
    let url = share["url"].as_str().unwrap();
    let dav = share["davUrl"].as_str().unwrap();
    let username = share["username"].as_str().unwrap();
    let password = share["password"].as_str().unwrap();
    assert!(!password.is_empty());
    let basic = STANDARD.encode(format!("{username}:{password}"));
    let auth = format!("Authorization: Basic {basic}\r\n");
    let item = "notes%20%26%20plans.txt";
    let download = format!("{url}download?path={item}");

    assert_eq!(request("GET", url, "").0, 401);
    assert_eq!(request("GET", &download, "").0, 401);
    let wrong = STANDARD.encode(format!("{username}:incorrect"));
    assert_eq!(
        request("GET", url, &format!("Authorization: Basic {wrong}\r\n")).0,
        401
    );
    assert_eq!(request("GET", url, &auth).0, 200);
    assert_eq!(request("HEAD", &download, &auth), (200, vec![]));
    let range = format!("{auth}Range: bytes=1-3\r\n");
    assert_eq!(request("GET", &download, &range), (206, b"lut".to_vec()));
    assert!((400..500).contains(&request("GET", &format!("{url}zip?path="), &auth).0));

    assert_eq!(request("PROPFIND", dav, "Depth: 1\r\n").0, 401);
    assert_eq!(request("OPTIONS", dav, "").0, 200);
    assert_eq!(
        request("PROPFIND", dav, &format!("{auth}Depth: infinity\r\n")).0,
        403
    );
    let (status, xml) = request("PROPFIND", dav, &format!("{auth}Depth: 1\r\n"));
    assert_eq!(status, 207);
    assert!(String::from_utf8(xml).unwrap().contains(item));
    let dav_file = format!("{dav}{item}");
    assert_eq!(request("GET", &dav_file, &auth), (200, b"Clutch".to_vec()));
    assert_eq!(request("DELETE", &dav_file, &auth).0, 405);
    assert_eq!(fs::read(file).unwrap(), b"Clutch");

    assert_eq!(host.execute(json!({"op":"list"}))[0]["id"], share["id"]);
    let code = host.execute(json!({"op":"qr","id":share["id"]}));
    let width = code["width"].as_u64().unwrap() as usize;
    assert_eq!(code["cells"].as_str().unwrap().len(), width * width);
    host.execute(json!({"op":"stop","id":share["id"]}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    assert_eq!(endpoint(url).0, endpoint(dav).0);
    // Cancellation wakes a separate listener task. Allow it to run.
    for _ in 0..20 {
        if TcpStream::connect_timeout(&endpoint(url).0, TIMEOUT).is_err() {
            return;
        }
        thread::sleep(Duration::from_millis(10));
    }
    panic!("listener still accepting connections after stop");
}

#[test]
fn independent_links_enforce_their_own_permissions() {
    let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
    let file = dir.path().join("hello.txt");
    fs::write(&file, b"hello").unwrap();
    let mut host = Host::start();
    let mut create = json!({
        "op":"create", "ip":"127.0.0.1", "path":dir.path(), "minutes":15,
        "access":"browse", "protect":false, "dav":false, "confirmDrive":false
    });
    let listing = host.execute(create.clone());
    let browse = listing["url"].as_str().unwrap();
    assert!(listing["password"].is_null() && listing["davUrl"].is_null());
    create["dav"] = json!(true);
    assert_eq!(host.send(create.clone())["ok"], false);
    create["access"] = json!("archive");
    let archive = host.execute(create.clone());
    let url = archive["url"].as_str().unwrap();
    let dav = archive["davUrl"].as_str().unwrap();
    assert_ne!(url, browse);
    assert_eq!(request("PROPFIND", dav, "Depth: 1\r\n").0, 401);
    assert_eq!(request("GET", browse, "").0, 200);
    for route in ["download?path=hello.txt", "zip?path="] {
        assert!((400..500).contains(&request("GET", &format!("{browse}{route}"), "").0));
    }
    let (status, bytes) = request("GET", &format!("{url}zip?path="), "");
    assert_eq!(status, 200);
    let mut zip = zip::ZipArchive::new(Cursor::new(bytes)).unwrap();
    let mut contents = String::new();
    let member = format!("{}/hello.txt", archive["name"].as_str().unwrap());
    zip.by_name(&member)
        .unwrap()
        .read_to_string(&mut contents)
        .unwrap();
    assert_eq!(contents, "hello");

    create["path"] = json!(file);
    create["access"] = json!("download");
    create["dav"] = json!(false);
    let single = host.execute(create);
    let direct = format!("{}download?path=", single["url"].as_str().unwrap());
    assert_eq!(request("GET", &direct, ""), (200, b"hello".to_vec()));
    host.execute(json!({"op":"stopAll"}));
    assert_eq!(host.execute(json!({"op":"list"})), json!([]));
    host.close_pipe();
}

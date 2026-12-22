//! Only the parent process can manage shares, via stdin and stdout.
mod control;
mod files;
mod http;
mod localsend;
mod names;
mod page;
mod session;

use session::Share;
use std::io::{self, BufRead, Write};

#[tokio::main(worker_threads = 2)]
async fn main() {
    let mut host = control::Host::new();
    let mut stdout = io::stdout().lock();
    // The main thread can block on the private pipe. The runtime workers
    // independently accept connections, stream files and expire links.
    for line in io::stdin().lock().lines().map_while(Result::ok) {
        let reply = host.execute(&line).await;
        if writeln!(stdout, "{reply}")
            .and_then(|_| stdout.flush())
            .is_err()
        {
            break;
        }
    }
    // EOF includes a desktop crash, sign-out, or a normal exit.
    host.stop_all();
}

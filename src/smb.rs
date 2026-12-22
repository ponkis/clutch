//! Embedded userspace SMB2/3 server backed by `smb-server`.
//! Connects natively from Apple iOS Files, macOS Finder, Android, and Windows
//! on an ephemeral port with zero Admin/UAC elevation.

use crate::session::Access;
use smb_server::{Access as SmbAccess, LocalFsBackend, Share as SmbShare, SmbServer};
use std::{
    net::{IpAddr, Ipv4Addr, SocketAddr},
    path::Path,
};
use tokio_util::sync::CancellationToken;

fn share_name(raw: &str) -> String {
    let cleaned: String = raw
        .chars()
        .filter(|&c| {
            !matches!(
                c,
                '\\' | '/' | '\0' | ':' | '*' | '?' | '"' | '<' | '>' | '|'
            ) && !c.is_control()
        })
        .collect();
    let trimmed = cleaned.trim();
    if trimmed.is_empty() || trimmed.eq_ignore_ascii_case("IPC$") {
        "Clutch".to_owned()
    } else {
        trimmed.to_owned()
    }
}

pub struct BoundSmb {
    pub addr: SocketAddr,
    pub share_name: String,
    server: SmbServer,
}

impl BoundSmb {
    pub async fn bind(
        path: &Path,
        display_name: &str,
        ip: Ipv4Addr,
        access: Access,
        password: Option<&str>,
    ) -> Result<Self, &'static str> {
        let mut backend =
            LocalFsBackend::new(path).map_err(|_| "Could not open this folder for SMB sharing.")?;
        if !access.can_write() {
            backend = backend.read_only();
        }

        let name = share_name(display_name);
        let mut builder = SmbServer::builder()
            .listen(SocketAddr::new(IpAddr::V4(ip), 0))
            .netbios_name("CLUTCH")
            .apple_extensions(true)
            .apple_model("Clutch")
            .share_listing(true)
            .max_connections(48);

        let share = if let Some(pass) = password {
            // Register both "clutch" and "guest" (smb-server matches usernames case-insensitively).
            builder = builder.user("clutch", pass).user("guest", pass);
            let smb_access = if access.can_write() {
                SmbAccess::ReadWrite
            } else {
                SmbAccess::Read
            };
            SmbShare::new(&name, backend)
                .user("clutch", smb_access)
                .user("guest", smb_access)
                .remark("Shared with Clutch")
        } else if access.can_write() {
            SmbShare::new(&name, backend)
                .public()
                .remark("Shared with Clutch")
        } else {
            SmbShare::new(&name, backend)
                .public_read_only()
                .remark("Shared with Clutch")
        };

        let server = builder
            .share(share)
            .build()
            .map_err(|_| "Could not configure the SMB server.")?;
        let addr = server
            .bind()
            .await
            .map_err(|_| "Could not start the SMB listener on that network.")?;
        Ok(Self {
            addr,
            share_name: name,
            server,
        })
    }

    pub fn spawn(self, cancel: CancellationToken) {
        let shutdown = self.server.shutdown_handle();
        tokio::spawn(async move {
            cancel.cancelled().await;
            shutdown.shutdown();
        });
        tokio::spawn(async move {
            let _ = self.server.serve().await;
        });
    }
}

use crate::files::Scope;
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use serde::{Deserialize, Serialize};
use std::{
    net::SocketAddr,
    sync::atomic::{AtomicU64, Ordering},
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use tokio_util::sync::CancellationToken;

#[derive(Debug, Clone, Copy, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
pub enum Access {
    Read,
    ReadWrite,
}

impl Access {
    pub fn can_write(self) -> bool {
        matches!(self, Self::ReadWrite)
    }
}

pub fn secret<const N: usize>() -> Result<String, &'static str> {
    let mut bytes = [0u8; N];
    getrandom::fill(&mut bytes).map_err(|_| "Could not generate a private link.")?;
    Ok(URL_SAFE_NO_PAD.encode(bytes))
}

/// Generates a uniformly random 6-digit numeric PIN for easy phone entry.
pub fn pin() -> Result<String, &'static str> {
    const LIMIT: u32 = (u32::MAX / 1_000_000) * 1_000_000;
    let mut bytes = [0u8; 4];
    loop {
        getrandom::fill(&mut bytes).map_err(|_| "Could not generate a temporary PIN.")?;
        let value = u32::from_le_bytes(bytes);
        if value < LIMIT {
            return Ok(format!("{:06}", value % 1_000_000));
        }
    }
}

pub struct Share {
    pub id: String,
    pub scope: Scope,
    pub addr: SocketAddr,
    pub access: Access,
    pub protect: bool,
    pub password: Option<String>,
    pub cookie_token: Option<String>,
    pub dav: bool,
    pub cancel: CancellationToken,
    pub downloads: AtomicU64,
    pub failed_pins: AtomicU64,
    until: Instant,
    expires: SystemTime,
}

impl Share {
    pub fn new(
        scope: Scope,
        addr: SocketAddr,
        access: Access,
        protect: bool,
        dav: bool,
        ttl: Duration,
    ) -> Result<Self, &'static str> {
        Ok(Self {
            id: secret::<8>()?,
            scope,
            addr,
            access,
            protect,
            dav,
            password: protect.then(pin).transpose()?,
            cookie_token: protect.then(secret::<24>).transpose()?,
            cancel: CancellationToken::new(),
            downloads: AtomicU64::new(0),
            failed_pins: AtomicU64::new(0),
            until: Instant::now() + ttl,
            expires: SystemTime::now() + ttl,
        })
    }

    // Use the earlier deadline so sleep or a backwards clock change
    // cannot silently extend access.
    pub fn remaining(&self) -> Duration {
        self.until.saturating_duration_since(Instant::now()).min(
            self.expires
                .duration_since(SystemTime::now())
                .unwrap_or_default(),
        )
    }

    pub fn active(&self) -> bool {
        !self.cancel.is_cancelled() && !self.remaining().is_zero()
    }

    pub fn base(&self) -> String {
        format!("/s/{}", self.id)
    }

    pub fn url(&self) -> String {
        format!("http://{}{}/", self.addr, self.base())
    }

    /// Clean, short WebDAV root URL directly on the share's dedicated port.
    pub fn dav_url(&self) -> String {
        format!("http://{}/", self.addr)
    }

    pub fn info(&self) -> serde_json::Value {
        serde_json::json!({
            "id": self.id,
            "url": self.url(),
            "name": self.scope.name(),
            "path": self.scope.path(),
            "directory": self.scope.is_dir(),
            "drive": self.scope.is_drive(),
            "bundle": self.scope.is_bundle(),
            "count": self.scope.item_count(),
            "access": self.access,
            "expires": self.expires.duration_since(UNIX_EPOCH).unwrap_or_default().as_secs(),
            "downloads": self.downloads.load(Ordering::Relaxed),
            "protect": self.protect,
            "username": self.password.as_ref().map(|_| "clutch"),
            "password": self.password,
            "davUrl": self.dav.then(|| self.dav_url()),
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn both_deadlines_and_cancellation_revoke_access() {
        let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
        let mut share = Share::new(
            Scope::open(dir.path()).unwrap(),
            "127.0.0.1:8888".parse().unwrap(),
            Access::Read,
            true,
            true,
            Duration::from_secs(90),
        )
        .unwrap();
        assert_eq!(share.password.as_deref().unwrap().len(), 6);
        assert!(
            share
                .password
                .as_deref()
                .unwrap()
                .chars()
                .all(|c| c.is_ascii_digit())
        );
        assert_eq!(share.dav_url(), "http://127.0.0.1:8888/");
        assert!(share.active());
        share.until = Instant::now();
        assert!(!share.active());
        share.until = Instant::now() + Duration::from_secs(90);
        share.expires = SystemTime::now();
        assert!(!share.active());
        share.expires = SystemTime::now() + Duration::from_secs(90);
        share.cancel.cancel();
        assert!(!share.active());
    }
}

use crate::{files::Scope, localsend::LocalSendHandle};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use serde::{Deserialize, Serialize};
use std::{
    net::SocketAddr,
    sync::{
        Arc,
        atomic::{AtomicU64, Ordering},
    },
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

pub struct Share {
    pub id: String,
    pub scope: Scope,
    pub addr: SocketAddr,
    pub access: Access,
    pub protect: bool,
    pub password: Option<String>,
    pub localsend: Option<Arc<LocalSendHandle>>,
    pub cancel: CancellationToken,
    pub downloads: AtomicU64,
    until: Instant,
    expires: SystemTime,
}

impl Share {
    pub fn new(
        scope: Scope,
        addr: SocketAddr,
        access: Access,
        protect: bool,
        password: Option<String>,
        localsend: Option<Arc<LocalSendHandle>>,
        ttl: Duration,
    ) -> Result<Self, &'static str> {
        Ok(Self {
            id: secret::<8>()?,
            scope,
            addr,
            access,
            protect,
            password,
            localsend,
            cancel: CancellationToken::new(),
            downloads: AtomicU64::new(0),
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
            "localSend": self.localsend.is_some(),
            "localSendPort": self.localsend.as_ref().map(|ls| ls.addr.port()),
            "localSendAlias": self.localsend.as_ref().map(|ls| ls.alias.as_str()),
            "localSendAddr": self.localsend.as_ref().map(|ls| ls.addr.to_string()),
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
            Some("secretpass".into()),
            None,
            Duration::from_secs(90),
        )
        .unwrap();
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

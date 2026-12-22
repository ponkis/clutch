use crate::{files::Scope, localsend::LocalSendHandle};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD};
use serde::{Deserialize, Serialize};
use std::{
    collections::HashMap,
    net::{IpAddr, SocketAddr},
    sync::{
        Arc, Mutex, RwLock,
        atomic::{AtomicU64, Ordering},
    },
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use tokio_util::sync::CancellationToken;

const PIN_MAX_FAILURES: u32 = 5;
const PIN_LOCKOUT_DURATION: Duration = Duration::from_secs(30);
const MAX_THROTTLE_IPS: usize = 128;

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

/// Generates a cryptographically uniform 8-digit numeric PIN (`00000000`–`99999999`).
pub fn pin8() -> Result<String, &'static str> {
    const RANGE: u32 = 100_000_000;
    const LIMIT: u32 = (u32::MAX / RANGE) * RANGE;
    loop {
        let mut bytes = [0u8; 4];
        getrandom::fill(&mut bytes).map_err(|_| "Could not generate a PIN.")?;
        let value = u32::from_le_bytes(bytes);
        if value < LIMIT {
            return Ok(format!("{:08}", value % RANGE));
        }
    }
}

#[derive(Debug, Clone)]
struct IpThrottleEntry {
    failures: u32,
    locked_until: Option<Instant>,
    last_seen: Instant,
}

#[derive(Default)]
pub struct PinThrottle {
    entries: HashMap<IpAddr, IpThrottleEntry>,
}

impl PinThrottle {
    pub fn is_locked(&mut self, ip: IpAddr) -> bool {
        let now = Instant::now();
        if let Some(entry) = self.entries.get_mut(&ip)
            && let Some(until) = entry.locked_until
        {
            if now < until {
                return true;
            }
            entry.locked_until = None;
            entry.failures = 0;
        }
        false
    }

    /// Records a failed PIN attempt and returns true if the IP is now locked out.
    pub fn record_failure(&mut self, ip: IpAddr) -> bool {
        let now = Instant::now();
        if self.entries.len() >= MAX_THROTTLE_IPS
            && !self.entries.contains_key(&ip)
            && let Some(oldest) = self
                .entries
                .iter()
                .min_by_key(|(_, e)| e.last_seen)
                .map(|(k, _)| *k)
        {
            self.entries.remove(&oldest);
        }
        let entry = self.entries.entry(ip).or_insert(IpThrottleEntry {
            failures: 0,
            locked_until: None,
            last_seen: now,
        });
        entry.last_seen = now;
        entry.failures = entry.failures.saturating_add(1);
        if entry.failures >= PIN_MAX_FAILURES {
            entry.locked_until = Some(now + PIN_LOCKOUT_DURATION);
            return true;
        }
        false
    }

    pub fn record_success(&mut self, ip: IpAddr) {
        self.entries.remove(&ip);
    }
}

/// Active web UI localization synchronized from the desktop app.
#[derive(Debug, Clone)]
pub struct WebLocale {
    pub lang: String,
    pub strings: HashMap<String, String>,
}

impl Default for WebLocale {
    fn default() -> Self {
        Self {
            lang: "en".to_owned(),
            strings: HashMap::new(),
        }
    }
}

impl WebLocale {
    pub fn new(lang: String, strings: HashMap<String, String>) -> Self {
        let clean_lang: String = lang
            .trim()
            .chars()
            .filter(|c| c.is_ascii_alphanumeric() || *c == '-')
            .take(16)
            .collect();
        Self {
            lang: if clean_lang.is_empty() {
                "en".to_owned()
            } else {
                clean_lang
            },
            strings,
        }
    }

    pub fn get<'a>(&'a self, key: &str, fallback: &'a str) -> &'a str {
        self.strings
            .get(key)
            .map(String::as_str)
            .filter(|s| !s.trim().is_empty())
            .unwrap_or(fallback)
    }

    pub fn format1(&self, key: &str, fallback: &str, a0: &str) -> String {
        self.get(key, fallback).replace("{0}", a0)
    }

    pub fn format2(&self, key: &str, fallback: &str, a0: &str, a1: &str) -> String {
        self.get(key, fallback)
            .replace("{0}", a0)
            .replace("{1}", a1)
    }
}

pub struct Share {
    pub id: String,
    pub scope: Scope,
    pub addr: SocketAddr,
    pub access: Access,
    pub protect: bool,
    pub pin: Option<String>,
    pub session_token: Option<String>,
    pub pin_throttle: Mutex<PinThrottle>,
    pub localsend: Option<Arc<LocalSendHandle>>,
    pub locale: Arc<RwLock<WebLocale>>,
    pub cancel: CancellationToken,
    pub downloads: AtomicU64,
    until: Instant,
    expires: SystemTime,
}

impl Share {
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        scope: Scope,
        addr: SocketAddr,
        access: Access,
        protect: bool,
        pin: Option<String>,
        localsend: Option<Arc<LocalSendHandle>>,
        locale: Arc<RwLock<WebLocale>>,
        ttl: Duration,
    ) -> Result<Self, &'static str> {
        let session_token = if protect { Some(secret::<16>()?) } else { None };
        Ok(Self {
            id: secret::<8>()?,
            scope,
            addr,
            access,
            protect,
            pin,
            session_token,
            pin_throttle: Mutex::new(PinThrottle::default()),
            localsend,
            locale,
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

    pub fn current_locale(&self) -> WebLocale {
        self.locale
            .read()
            .map(|guard| guard.clone())
            .unwrap_or_default()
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
            "pin": self.pin,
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
    fn pin8_produces_eight_ascii_digits() {
        for _ in 0..50 {
            let pin = pin8().unwrap();
            assert_eq!(pin.len(), 8);
            assert!(pin.bytes().all(|b| b.is_ascii_digit()));
        }
    }

    #[test]
    fn throttle_locks_after_repeated_failures_and_clears_on_success() {
        let mut throttle = PinThrottle::default();
        let ip: IpAddr = "127.0.0.1".parse().unwrap();
        for _ in 0..4 {
            assert!(!throttle.record_failure(ip));
            assert!(!throttle.is_locked(ip));
        }
        assert!(throttle.record_failure(ip));
        assert!(throttle.is_locked(ip));
        throttle.record_success(ip);
        assert!(!throttle.is_locked(ip));
    }

    #[test]
    fn both_deadlines_and_cancellation_revoke_access() {
        let dir = tempfile::TempDir::with_prefix("clutch").unwrap();
        let mut share = Share::new(
            Scope::open(dir.path()).unwrap(),
            "127.0.0.1:8888".parse().unwrap(),
            Access::Read,
            true,
            Some("12345678".into()),
            None,
            Arc::new(RwLock::new(WebLocale::default())),
            Duration::from_secs(90),
        )
        .unwrap();
        assert!(share.active());
        assert!(share.session_token.is_some());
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

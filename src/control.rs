use crate::{
    Share,
    files::Scope,
    http,
    localsend::{BoundLocalSend, DEFAULT_PORT},
    names,
    session::{Access, WebLocale, pin8},
};
use qrcode::{Color, QrCode};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    net::{IpAddr, Ipv4Addr},
    path::PathBuf,
    sync::{Arc, RwLock, Weak},
    time::Duration,
};
use tokio::net::TcpListener;

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase", deny_unknown_fields)]
enum Command {
    Networks,
    SessionInfo,
    SetDeviceName {
        name: String,
    },
    RandomizeDeviceName,
    SetLocale {
        lang: String,
        #[serde(default)]
        strings: HashMap<String, String>,
    },
    Create {
        #[serde(default)]
        path: Option<PathBuf>,
        #[serde(default)]
        paths: Vec<PathBuf>,
        ip: Ipv4Addr,
        minutes: u32,
        access: Access,
        protect: bool,
        #[serde(rename = "localSend", default)]
        local_send: bool,
        #[serde(rename = "confirmDrive", default)]
        confirm_drive: bool,
    },
    List,
    Qr {
        id: String,
    },
    LocalSendDevices {
        id: String,
        #[serde(default)]
        refresh: bool,
    },
    LocalSendProbe {
        id: String,
        ip: Ipv4Addr,
        #[serde(default = "default_ls_port")]
        port: u16,
    },
    LocalSendSend {
        id: String,
        fingerprint: String,
        #[serde(default)]
        pin: Option<String>,
    },
    LocalSendCancel {
        id: String,
    },
    Stop {
        id: String,
    },
    StopAll,
}

fn default_ls_port() -> u16 {
    DEFAULT_PORT
}

fn networks() -> Vec<Value> {
    let mut result = Vec::new();
    for adapter in if_addrs::get_if_addrs().unwrap_or_default() {
        if let IpAddr::V4(ip) = adapter.ip()
            && adapter.is_oper_up()
            && ip.is_private()
        {
            result.push(json!({ "ip": ip, "name": adapter.name }));
        }
    }
    result.push(json!({ "ip": Ipv4Addr::LOCALHOST, "name": "This PC only" }));
    result
}

pub struct Host {
    // The listener owns its share. Expiration releases file handles even
    // if the desktop doesn't poll again.
    shares: Vec<Weak<Share>>,
    device_name: Arc<RwLock<String>>,
    locale: Arc<RwLock<WebLocale>>,
}

impl Default for Host {
    fn default() -> Self {
        Self::new()
    }
}

impl Host {
    pub fn new() -> Self {
        Self {
            shares: Vec::new(),
            device_name: Arc::new(RwLock::new(names::generate_device_name())),
            locale: Arc::new(RwLock::new(WebLocale::default())),
        }
    }

    fn current_device_name(&self) -> String {
        self.device_name
            .read()
            .map(|guard| guard.clone())
            .unwrap_or_else(|_| "Clutch".to_owned())
    }

    fn update_device_name(&self, next: String) {
        if let Ok(mut guard) = self.device_name.write() {
            *guard = next;
        }
        for share in self.shares.iter().filter_map(Weak::upgrade) {
            if let Some(ls) = share.localsend.as_ref() {
                ls.reannounce();
            }
        }
    }

    pub async fn execute(&mut self, input: &str) -> Value {
        self.shares
            .retain(|weak| weak.upgrade().is_some_and(|share| share.active()));
        let result = match serde_json::from_str(input) {
            Ok(command) => self.handle(command).await,
            Err(_) => Err("Invalid request."),
        };
        match result {
            Ok(value) => json!({ "ok": true, "data": value }),
            Err(message) => json!({ "ok": false, "error": message }),
        }
    }

    pub fn stop_all(&mut self) {
        for share in self.shares.drain(..).filter_map(|weak| weak.upgrade()) {
            share.cancel.cancel();
        }
    }

    async fn handle(&mut self, command: Command) -> Result<Value, &'static str> {
        match command {
            Command::Networks => Ok(json!(networks())),
            Command::SessionInfo => Ok(json!({
                "deviceName": self.current_device_name(),
            })),
            Command::SetDeviceName { name } => {
                let normalized = names::normalize_device_name(&name)?;
                self.update_device_name(normalized.clone());
                Ok(json!({
                    "deviceName": normalized,
                }))
            }
            Command::RandomizeDeviceName => {
                let current = self.current_device_name();
                let next = names::generate_different_device_name(&current);
                self.update_device_name(next.clone());
                Ok(json!({
                    "deviceName": next,
                }))
            }
            Command::SetLocale { lang, strings } => {
                if let Ok(mut guard) = self.locale.write() {
                    *guard = WebLocale::new(lang, strings);
                }
                Ok(Value::Null)
            }
            Command::List => Ok(self
                .shares
                .iter()
                .rev()
                .filter_map(Weak::upgrade)
                .map(|s| s.info())
                .collect()),
            Command::Stop { id } => {
                if let Some(share) = self
                    .shares
                    .iter()
                    .filter_map(Weak::upgrade)
                    .find(|s| s.id == id)
                {
                    share.cancel.cancel();
                }
                Ok(Value::Null)
            }
            Command::StopAll => {
                self.stop_all();
                Ok(Value::Null)
            }
            Command::Qr { id } => {
                let share = self.find_share(&id)?;
                let code = QrCode::new(share.url()).map_err(|_| "Unable to encode this link.")?;
                let cells: String = code
                    .to_colors()
                    .iter()
                    .map(|c| if *c == Color::Dark { '1' } else { '0' })
                    .collect();
                Ok(json!({"width": code.width(), "cells": cells}))
            }
            Command::LocalSendDevices { id, refresh } => {
                let share = self.find_share(&id)?;
                let ls = share
                    .localsend
                    .as_ref()
                    .ok_or("LocalSend is not enabled for this share.")?;
                Ok(ls.snapshot(refresh).await)
            }
            Command::LocalSendProbe { id, ip, port } => {
                let share = self.find_share(&id)?;
                let ls = share
                    .localsend
                    .as_ref()
                    .ok_or("LocalSend is not enabled for this share.")?;
                ls.probe_ip(ip, port).await
            }
            Command::LocalSendSend {
                id,
                fingerprint,
                pin,
            } => {
                let share = self.find_share(&id)?;
                let ls = share
                    .localsend
                    .as_ref()
                    .ok_or("LocalSend is not enabled for this share.")?
                    .clone();
                ls.start_send(share, &fingerprint, pin).await?;
                Ok(Value::Null)
            }
            Command::LocalSendCancel { id } => {
                let share = self.find_share(&id)?;
                if let Some(ls) = share.localsend.as_ref() {
                    ls.cancel_send().await;
                }
                Ok(Value::Null)
            }
            Command::Create {
                path,
                mut paths,
                ip,
                minutes,
                access,
                protect,
                local_send,
                confirm_drive,
            } => {
                if self.shares.len() >= 24 {
                    return Err("Stop a link before creating more. Up to 24 links can be live.");
                }
                if !(1..=10080).contains(&minutes) {
                    return Err("Choose an expiration between one minute and seven days.");
                }
                if !(ip.is_private() || ip == Ipv4Addr::LOCALHOST) {
                    return Err("Choose a private network or this PC.");
                }
                if paths.is_empty()
                    && let Some(single) = path
                {
                    paths.push(single);
                }
                let scope = Scope::open_many(&paths).map_err(|_| {
                    "Can't share this selection. Check that all items are readable local files or folders."
                })?;
                if scope.is_drive() && !confirm_drive {
                    return Err("Confirm sharing the entire drive first.");
                }
                if (!scope.is_dir() || scope.is_bundle()) && access != Access::Read {
                    return Err("Only single folders and drives support Read & write access.");
                }
                if scope.is_drive() && local_send {
                    return Err(
                        "LocalSend isn't available for entire drives. Select specific files or folders.",
                    );
                }
                let pin = protect.then(pin8).transpose()?;
                let bound_ls = if local_send {
                    Some(BoundLocalSend::bind(ip, self.device_name.clone()).await?)
                } else {
                    None
                };
                let listener = TcpListener::bind((ip, 0)).await.map_err(
                    |_| "Can't listen on that network. Check your connection and try again.",
                )?;
                let addr = listener
                    .local_addr()
                    .map_err(|_| "Can't determine the local address.")?;
                let ttl = Duration::from_secs(u64::from(minutes) * 60);
                let ls_handle = bound_ls.as_ref().map(|b| b.handle.clone());
                let share = Arc::new(Share::new(
                    scope,
                    addr,
                    access,
                    protect,
                    pin,
                    ls_handle,
                    self.locale.clone(),
                    ttl,
                )?);
                if let Some(ls) = bound_ls {
                    ls.spawn(share.clone());
                }
                tokio::spawn(http::serve(listener, share.clone()));
                let info = share.info();
                self.shares.push(Arc::downgrade(&share));
                Ok(info)
            }
        }
    }

    fn find_share(&self, id: &str) -> Result<Arc<Share>, &'static str> {
        self.shares
            .iter()
            .filter_map(Weak::upgrade)
            .find(|s| s.id == id)
            .ok_or("Link expired.")
    }
}

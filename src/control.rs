use crate::{
    Share,
    files::Scope,
    http,
    session::{Access, secret},
    smb::BoundSmb,
};
use qrcode::{Color, QrCode};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    net::{IpAddr, Ipv4Addr},
    path::PathBuf,
    sync::{Arc, Weak},
    time::Duration,
};
use tokio::net::TcpListener;

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase", deny_unknown_fields)]
enum Command {
    Networks,
    Create {
        #[serde(default)]
        path: Option<PathBuf>,
        #[serde(default)]
        paths: Vec<PathBuf>,
        ip: Ipv4Addr,
        minutes: u32,
        access: Access,
        protect: bool,
        #[serde(default)]
        smb: bool,
        #[serde(rename = "confirmDrive", default)]
        confirm_drive: bool,
    },
    List,
    Qr {
        id: String,
    },
    Stop {
        id: String,
    },
    StopAll,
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

#[derive(Default)]
pub struct Host {
    // The listener owns its share. Expiration releases file handles even
    // if the desktop doesn't poll again.
    shares: Vec<Weak<Share>>,
}

impl Host {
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
                let share = self
                    .shares
                    .iter()
                    .filter_map(Weak::upgrade)
                    .find(|s| s.id == id)
                    .ok_or("Link expired.")?;
                let code = QrCode::new(share.url()).map_err(|_| "Unable to encode this link.")?;
                let cells: String = code
                    .to_colors()
                    .iter()
                    .map(|c| if *c == Color::Dark { '1' } else { '0' })
                    .collect();
                Ok(json!({"width": code.width(), "cells": cells}))
            }
            Command::Create {
                path,
                mut paths,
                ip,
                minutes,
                access,
                protect,
                smb,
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
                if (!scope.is_dir() || scope.is_bundle()) && smb {
                    return Err("SMB sharing is available for single folders and drives.");
                }
                let password = protect.then(secret::<12>).transpose()?;
                let bound_smb = if smb {
                    Some(
                        BoundSmb::bind(scope.path(), scope.name(), ip, access, password.as_deref())
                            .await?,
                    )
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
                let smb_info = bound_smb.as_ref().map(|b| (b.addr, b.share_name.clone()));
                let share = Arc::new(Share::new(
                    scope, addr, access, protect, password, smb_info, ttl,
                )?);
                if let Some(smb_server) = bound_smb {
                    smb_server.spawn(share.cancel.clone());
                }
                tokio::spawn(http::serve(listener, share.clone()));
                let info = share.info();
                self.shares.push(Arc::downgrade(&share));
                Ok(info)
            }
        }
    }
}

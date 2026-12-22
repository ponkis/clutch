//! One user-selected root or a virtual bundle of selected items.
//! HTTP, DAV and archives all go through this boundary.

use std::{
    collections::HashSet,
    fs::{self, File, Metadata},
    io,
    path::{Path, PathBuf},
    time::SystemTime,
};

mod archive;
#[cfg(test)]
mod tests;
#[cfg(windows)]
mod windows;

const MAX_CHILDREN: usize = 10_000;
const MAX_BUNDLE_ITEMS: usize = 1_000;
const MAX_DEPTH: usize = 64;
const MAX_PATH_BYTES: usize = 4096;

#[derive(Debug)]
struct BundleMember {
    name: String,
    scope: Scope,
}

#[derive(Debug)]
enum Kind {
    Single {
        source: PathBuf,
        root: PathBuf,
        directory: bool,
        // Keep the original selection in place for the lifetime of the link.
        #[cfg(windows)]
        _root_handle: File,
    },
    Bundle {
        display_path: PathBuf,
        members: Vec<BundleMember>,
    },
}

#[derive(Debug)]
pub struct Scope {
    name: String,
    kind: Kind,
}

#[derive(Debug)]
pub struct Entry {
    pub name: String,
    pub is_dir: bool,
    pub size: u64,
    pub modified: Option<SystemTime>,
}

impl Entry {
    fn new(name: String, metadata: &Metadata) -> Self {
        Self {
            name,
            is_dir: metadata.is_dir(),
            size: if metadata.is_file() {
                metadata.len()
            } else {
                0
            },
            modified: metadata.modified().ok(),
        }
    }
}

struct Located {
    path: PathBuf,
    metadata: Metadata,
    // Pin each verified ancestor through the final open or enumeration.
    #[cfg(windows)]
    handles: Vec<File>,
}

fn denied() -> io::Error {
    io::Error::new(
        io::ErrorKind::PermissionDenied,
        "Item is outside this share",
    )
}

fn valid_name(name: &str) -> bool {
    // Reject Windows devices even with extensions, NTFS alternate data streams,
    // and names Win32 would silently normalize or an unzipper could reinterpret.
    if name.is_empty()
        || name.ends_with([' ', '.'])
        || name.contains(['/', '\\', ':', '<', '>', '"', '|', '?', '*'])
        || name.chars().any(char::is_control)
    {
        return false;
    }
    let stem = name
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end()
        .to_ascii_uppercase();
    !matches!(
        stem.as_str(),
        "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$" | "CLOCK$"
    ) && !stem
        .strip_prefix("COM")
        .or_else(|| stem.strip_prefix("LPT"))
        .is_some_and(|suffix| {
            matches!(
                suffix,
                "0" | "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
            )
        })
}

fn supported(metadata: &Metadata) -> bool {
    #[cfg(windows)]
    if windows::is_reparse_point(metadata) {
        return false;
    }
    metadata.is_file() || metadata.is_dir()
}

fn visible(metadata: &Metadata) -> bool {
    #[cfg(windows)]
    if windows::hidden_or_system(metadata) {
        return false;
    }
    supported(metadata)
}

fn disambiguate(base: &str, used: &mut HashSet<String>) -> String {
    if used.insert(base.to_lowercase()) {
        return base.to_owned();
    }
    let (stem, ext) = match base.rsplit_once('.') {
        Some((s, e)) if !s.is_empty() => (s, Some(e)),
        _ => (base, None),
    };
    for n in 1u32..10_000 {
        let candidate = match ext {
            Some(e) => format!("{stem} ({n}).{e}"),
            None => format!("{stem} ({n})"),
        };
        if used.insert(candidate.to_lowercase()) {
            return candidate;
        }
    }
    base.to_owned()
}

impl Scope {
    pub fn open(path: &Path) -> io::Result<Self> {
        #[cfg(windows)]
        windows::validate_source(path)?;
        let source = std::path::absolute(path)?;
        if !supported(&fs::symlink_metadata(&source)?) {
            return Err(denied());
        }
        let root = source.canonicalize()?;
        #[cfg(windows)]
        let handle = {
            windows::validate_source(&root)?;
            windows::open_checked(&root)?
        };
        let metadata = fs::symlink_metadata(&root)?;
        if !supported(&metadata) {
            return Err(denied());
        }
        let name = match root.file_name() {
            Some(name) => name
                .to_str()
                .filter(|s| valid_name(s))
                .ok_or_else(denied)?
                .to_owned(),
            #[cfg(windows)]
            None => windows::drive_name(&root)?,
            #[cfg(not(windows))]
            None => "Drive".to_owned(),
        };
        Ok(Self {
            name,
            kind: Kind::Single {
                source,
                root,
                directory: metadata.is_dir(),
                #[cfg(windows)]
                _root_handle: handle,
            },
        })
    }

    /// Opens one item directly or multiple items as a confined virtual bundle.
    pub fn open_many(paths: &[PathBuf]) -> io::Result<Self> {
        if paths.is_empty() || paths.len() > MAX_BUNDLE_ITEMS {
            return Err(denied());
        }
        if paths.len() == 1 {
            return Self::open(&paths[0]);
        }
        let mut used = HashSet::new();
        let mut members = Vec::with_capacity(paths.len());
        let mut display_path: Option<PathBuf> = None;
        for path in paths {
            let scope = Self::open(path)?;
            if scope.is_drive() {
                return Err(denied());
            }
            if display_path.is_none() {
                display_path = scope.path().parent().map(Path::to_path_buf);
            }
            let name = disambiguate(scope.name(), &mut used);
            members.push(BundleMember { name, scope });
        }
        members.sort_by_cached_key(|m| (!m.scope.is_dir(), m.name.to_lowercase()));
        let count = members.len();
        Ok(Self {
            name: format!("{count} items"),
            kind: Kind::Bundle {
                display_path: display_path.unwrap_or_default(),
                members,
            },
        })
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn path(&self) -> &Path {
        match &self.kind {
            Kind::Single { source, .. } => source,
            Kind::Bundle { display_path, .. } => display_path,
        }
    }

    pub fn is_dir(&self) -> bool {
        match &self.kind {
            Kind::Single { directory, .. } => *directory,
            Kind::Bundle { .. } => true,
        }
    }

    pub fn is_drive(&self) -> bool {
        match &self.kind {
            Kind::Single { root, .. } => root.parent().is_none(),
            Kind::Bundle { .. } => false,
        }
    }

    pub fn is_bundle(&self) -> bool {
        matches!(self.kind, Kind::Bundle { .. })
    }

    pub fn item_count(&self) -> usize {
        match &self.kind {
            Kind::Single { .. } => 1,
            Kind::Bundle { members, .. } => members.len(),
        }
    }

    fn split_bundle<'a>(&self, relative: &'a str) -> io::Result<(&BundleMember, &'a str)> {
        let Kind::Bundle { members, .. } = &self.kind else {
            return Err(denied());
        };
        let (head, tail) = match relative.split_once('/') {
            Some((h, t)) => (h, t),
            None => (relative, ""),
        };
        let member = members
            .iter()
            .find(|m| m.name == head)
            .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, "Item not found"))?;
        Ok((member, tail))
    }

    /// The empty string denotes the selected object, even for a single file.
    /// All other names arrive decoded once and use only '/' as a separator.
    fn locate(&self, relative: &str) -> io::Result<Located> {
        let Kind::Single {
            root, directory, ..
        } = &self.kind
        else {
            return Err(denied());
        };
        if relative.len() > MAX_PATH_BYTES || relative.split('/').count() > MAX_DEPTH {
            return Err(denied());
        }
        let mut path = root.clone();
        let mut metadata = fs::symlink_metadata(&path)?;
        if !supported(&metadata) || metadata.is_dir() != *directory {
            return Err(denied());
        }
        #[cfg(windows)]
        let mut handles = Vec::new();
        if !relative.is_empty() {
            for part in relative.split('/') {
                if !metadata.is_dir() || part.starts_with('.') || !valid_name(part) {
                    return Err(denied());
                }
                path.push(part);
                #[cfg(windows)]
                {
                    let handle = windows::open_checked(&path)?;
                    metadata = handle.metadata()?;
                    handles.push(handle);
                }
                #[cfg(not(windows))]
                {
                    metadata = fs::symlink_metadata(&path)?;
                }
                if !visible(&metadata) {
                    return Err(denied());
                }
            }
        }
        #[cfg(not(windows))]
        if path.canonicalize()? != path {
            return Err(denied());
        }
        Ok(Located {
            path,
            metadata,
            #[cfg(windows)]
            handles,
        })
    }

    pub fn entry(&self, relative: &str) -> io::Result<Entry> {
        if matches!(self.kind, Kind::Bundle { .. }) {
            if relative.is_empty() {
                return Ok(Entry {
                    name: self.name.clone(),
                    is_dir: true,
                    size: 0,
                    modified: None,
                });
            }
            let (member, tail) = self.split_bundle(relative)?;
            let mut entry = member.scope.entry(tail)?;
            if tail.is_empty() {
                entry.name = member.name.clone();
            }
            return Ok(entry);
        }
        let item = self.locate(relative)?;
        let name = if relative.is_empty() {
            self.name()
        } else {
            relative.rsplit('/').next().ok_or_else(denied)?
        };
        Ok(Entry::new(name.to_owned(), &item.metadata))
    }

    pub fn list(&self, relative: &str) -> io::Result<Vec<Entry>> {
        if let Kind::Bundle { members, .. } = &self.kind {
            if relative.is_empty() {
                let mut entries = Vec::with_capacity(members.len());
                for member in members {
                    if let Ok(mut entry) = member.scope.entry("") {
                        entry.name = member.name.clone();
                        entries.push(entry);
                    }
                }
                return Ok(entries);
            }
            let (member, tail) = self.split_bundle(relative)?;
            return member.scope.list(tail);
        }
        let item = self.locate(relative)?;
        if !item.metadata.is_dir() || relative.split('/').count() >= MAX_DEPTH {
            return Err(denied());
        }
        let mut entries = Vec::new();
        for (index, row) in fs::read_dir(&item.path)?.enumerate() {
            if index >= MAX_CHILDREN {
                return Err(io::Error::other("Too many items in this folder"));
            }
            let row = row?;
            let Ok(name) = row.file_name().into_string() else {
                continue;
            };
            if name.starts_with('.') || !valid_name(&name) {
                continue;
            }
            let metadata = row.metadata()?;
            if visible(&metadata) {
                entries.push(Entry::new(name, &metadata));
            }
        }
        entries.sort_by_cached_key(|e| (!e.is_dir, e.name.to_lowercase()));
        Ok(entries)
    }

    pub fn file(&self, relative: &str) -> io::Result<File> {
        if matches!(self.kind, Kind::Bundle { .. }) {
            if relative.is_empty() {
                return Err(denied());
            }
            let (member, tail) = self.split_bundle(relative)?;
            return member.scope.file(tail);
        }
        let item = self.locate(relative)?;
        if !item.metadata.is_file() {
            return Err(denied());
        }
        #[cfg(windows)]
        let file = match item.handles.into_iter().next_back() {
            Some(handle) => handle,
            // Each request for the selected file needs its own seek position.
            None => windows::open_checked(&item.path)?,
        };
        #[cfg(not(windows))]
        let file = File::open(&item.path)?;
        let opened = file.metadata()?;
        if !opened.is_file() || (!relative.is_empty() && !visible(&opened)) {
            return Err(denied());
        }
        #[cfg(unix)]
        {
            use std::os::unix::fs::MetadataExt;
            if (opened.dev(), opened.ino()) != (item.metadata.dev(), item.metadata.ino()) {
                return Err(denied());
            }
        }
        Ok(file)
    }

    fn locate_parent<'a>(&self, relative: &'a str) -> io::Result<(Located, &'a str)> {
        if !self.is_dir()
            || self.is_bundle()
            || relative.is_empty()
            || relative.len() > MAX_PATH_BYTES
            || relative.split('/').count() > MAX_DEPTH
        {
            return Err(denied());
        }
        let (parent, name) = match relative.rsplit_once('/') {
            Some((parent, name)) => (parent, name),
            None => ("", relative),
        };
        if name.starts_with('.') || !valid_name(name) {
            return Err(denied());
        }
        let located = self.locate(parent)?;
        if !located.metadata.is_dir() {
            return Err(denied());
        }
        Ok((located, name))
    }

    /// Creates or truncates a confined regular file. Returns `(file, existed)`.
    pub fn write_file(&self, relative: &str) -> io::Result<(File, bool)> {
        let (parent, name) = self.locate_parent(relative)?;
        let target = parent.path.join(name);
        let existed = match fs::symlink_metadata(&target) {
            Ok(meta) => {
                if !visible(&meta) || !meta.is_file() {
                    return Err(denied());
                }
                true
            }
            Err(err) if err.kind() == io::ErrorKind::NotFound => false,
            Err(err) => return Err(err),
        };
        #[cfg(windows)]
        let file = windows::open_write_checked(&target)?;
        #[cfg(not(windows))]
        let file = {
            let file = File::options()
                .read(true)
                .write(true)
                .create(true)
                .open(&target)?;
            if target.canonicalize()? != target {
                return Err(denied());
            }
            let meta = file.metadata()?;
            if !visible(&meta) || !meta.is_file() {
                return Err(denied());
            }
            file.set_len(0)?;
            file
        };
        Ok((file, existed))
    }

    /// Creates a new confined regular file without overwriting an existing entry,
    /// appending `" (n)"` to the stem when needed. Returns `(final_name, file)`.
    pub fn create_unique_file(
        &self,
        parent_rel: &str,
        desired: &str,
    ) -> io::Result<(String, File)> {
        if self.is_bundle() {
            return Err(denied());
        }
        let base_name = desired.trim();
        if base_name.starts_with('.') || !valid_name(base_name) {
            return Err(denied());
        }
        let parent = self.locate(parent_rel)?;
        if !parent.metadata.is_dir()
            || (!parent_rel.is_empty() && parent_rel.split('/').count() >= MAX_DEPTH)
        {
            return Err(denied());
        }
        let (stem, ext) = match base_name.rsplit_once('.') {
            Some((s, e)) if !s.is_empty() => (s, Some(e)),
            _ => (base_name, None),
        };
        for attempt in 0u32..1000 {
            let candidate = if attempt == 0 {
                base_name.to_owned()
            } else if let Some(ext) = ext {
                format!("{stem} ({attempt}).{ext}")
            } else {
                format!("{stem} ({attempt})")
            };
            if !valid_name(&candidate) {
                return Err(denied());
            }
            let target = parent.path.join(&candidate);
            if fs::symlink_metadata(&target).is_ok() {
                continue;
            }
            let rel = if parent_rel.is_empty() {
                candidate.clone()
            } else {
                format!("{parent_rel}/{candidate}")
            };
            let (file, existed) = self.write_file(&rel)?;
            if !existed {
                return Ok((candidate, file));
            }
        }
        Err(io::Error::new(
            io::ErrorKind::AlreadyExists,
            "Too many files with that name",
        ))
    }

    pub fn create_dir(&self, relative: &str) -> io::Result<()> {
        let (parent, name) = self.locate_parent(relative)?;
        let target = parent.path.join(name);
        if fs::symlink_metadata(&target).is_ok() {
            return Err(io::Error::new(
                io::ErrorKind::AlreadyExists,
                "Item already exists",
            ));
        }
        fs::create_dir(&target)
    }

    pub fn remove(&self, relative: &str) -> io::Result<()> {
        let (parent, name) = self.locate_parent(relative)?;
        let target = parent.path.join(name);
        let meta = fs::symlink_metadata(&target)?;
        if !visible(&meta) {
            return Err(denied());
        }
        if meta.is_dir() {
            remove_dir_confined(&target, 0)
        } else {
            fs::remove_file(&target)
        }
    }

    /// Moves a confined file or directory within this share. Returns `existed` for destination.
    pub fn rename(&self, from: &str, to: &str, overwrite: bool) -> io::Result<bool> {
        if from == to {
            let _ = self.locate(from)?;
            return Ok(true);
        }
        if to.starts_with(from) && to.as_bytes().get(from.len()) == Some(&b'/') {
            return Err(denied());
        }
        let (src_parent, src_name) = self.locate_parent(from)?;
        let src_path = src_parent.path.join(src_name);
        let src_meta = fs::symlink_metadata(&src_path)?;
        if !visible(&src_meta) {
            return Err(denied());
        }
        let (dst_parent, dst_name) = self.locate_parent(to)?;
        let dst_path = dst_parent.path.join(dst_name);
        let existed = match fs::symlink_metadata(&dst_path) {
            Ok(meta) => {
                if !overwrite {
                    return Err(io::Error::new(
                        io::ErrorKind::AlreadyExists,
                        "Destination already exists",
                    ));
                }
                if !visible(&meta) {
                    return Err(denied());
                }
                if meta.is_dir() {
                    remove_dir_confined(&dst_path, 0)?;
                } else {
                    fs::remove_file(&dst_path)?;
                }
                true
            }
            Err(err) if err.kind() == io::ErrorKind::NotFound => false,
            Err(err) => return Err(err),
        };
        fs::rename(&src_path, &dst_path)?;
        Ok(existed)
    }

    /// Copies a confined file or directory within this share. Returns `existed` for destination.
    pub fn copy_item(&self, from: &str, to: &str, overwrite: bool) -> io::Result<bool> {
        if from == to || (to.starts_with(from) && to.as_bytes().get(from.len()) == Some(&b'/')) {
            return Err(denied());
        }
        let src = self.locate(from)?;
        let (dst_parent, dst_name) = self.locate_parent(to)?;
        let dst_path = dst_parent.path.join(dst_name);
        let existed = match fs::symlink_metadata(&dst_path) {
            Ok(meta) => {
                if !overwrite {
                    return Err(io::Error::new(
                        io::ErrorKind::AlreadyExists,
                        "Destination already exists",
                    ));
                }
                if !visible(&meta) {
                    return Err(denied());
                }
                if meta.is_dir() {
                    remove_dir_confined(&dst_path, 0)?;
                } else {
                    fs::remove_file(&dst_path)?;
                }
                true
            }
            Err(err) if err.kind() == io::ErrorKind::NotFound => false,
            Err(err) => return Err(err),
        };
        let mut count = 0usize;
        copy_confined(&src.path, &dst_path, 0, &mut count)?;
        Ok(existed)
    }
}

fn remove_dir_confined(dir: &Path, depth: usize) -> io::Result<()> {
    if depth > MAX_DEPTH {
        return Err(denied());
    }
    for entry in fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();
        let meta = fs::symlink_metadata(&path)?;
        if !visible(&meta) {
            return Err(denied());
        }
        if meta.is_dir() {
            remove_dir_confined(&path, depth + 1)?;
        } else {
            fs::remove_file(&path)?;
        }
    }
    fs::remove_dir(dir)
}

fn copy_confined(src: &Path, dst: &Path, depth: usize, count: &mut usize) -> io::Result<()> {
    if depth > MAX_DEPTH || *count >= MAX_CHILDREN {
        return Err(denied());
    }
    let meta = fs::symlink_metadata(src)?;
    if !visible(&meta) {
        return Err(denied());
    }
    *count += 1;
    if meta.is_dir() {
        fs::create_dir(dst)?;
        for entry in fs::read_dir(src)? {
            let entry = entry?;
            let Ok(name) = entry.file_name().into_string() else {
                continue;
            };
            if name.starts_with('.') || !valid_name(&name) {
                continue;
            }
            let child_src = entry.path();
            let child_meta = fs::symlink_metadata(&child_src)?;
            if visible(&child_meta) {
                copy_confined(&child_src, &dst.join(name), depth + 1, count)?;
            }
        }
    } else {
        fs::copy(src, dst)?;
    }
    Ok(())
}

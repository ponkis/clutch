//! One user-selected root. HTTP, DAV and archives all go through this boundary.

use std::{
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
const MAX_DEPTH: usize = 64;
const MAX_PATH_BYTES: usize = 4096;

#[derive(Debug)]
pub struct Scope {
    source: PathBuf,
    root: PathBuf,
    name: String,
    directory: bool,
    // Keep the original selection in place for the lifetime of the link.
    #[cfg(windows)]
    _root_handle: File,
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
            source,
            root,
            name,
            directory: metadata.is_dir(),
            #[cfg(windows)]
            _root_handle: handle,
        })
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn path(&self) -> &Path {
        &self.source
    }

    pub fn is_dir(&self) -> bool {
        self.directory
    }

    pub fn is_drive(&self) -> bool {
        self.root.parent().is_none()
    }

    /// The empty string denotes the selected object, even for a single file.
    /// All other names arrive decoded once and use only '/' as a separator.
    fn locate(&self, relative: &str) -> io::Result<Located> {
        if relative.len() > MAX_PATH_BYTES || relative.split('/').count() > MAX_DEPTH {
            return Err(denied());
        }
        let mut path = self.root.clone();
        let mut metadata = fs::symlink_metadata(&path)?;
        if !supported(&metadata) || metadata.is_dir() != self.directory {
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
        let item = self.locate(relative)?;
        let name = if relative.is_empty() {
            self.name()
        } else {
            relative.rsplit('/').next().ok_or_else(denied)?
        };
        Ok(Entry::new(name.to_owned(), &item.metadata))
    }

    pub fn list(&self, relative: &str) -> io::Result<Vec<Entry>> {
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
        if !self.directory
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

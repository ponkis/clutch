use super::{denied, valid_name};
use std::{
    fs::{File, Metadata},
    io,
    os::windows::{
        ffi::OsStrExt,
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
    path::{Component, Path, Prefix},
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_HIDDEN, FILE_ATTRIBUTE_REPARSE_POINT, FILE_ATTRIBUTE_SYSTEM,
    FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT, FILE_NAME_NORMALIZED,
    FILE_SHARE_READ, FILE_SHARE_WRITE, GetFinalPathNameByHandleW,
};

pub(super) fn is_reparse_point(metadata: &Metadata) -> bool {
    metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
}

pub(super) fn hidden_or_system(metadata: &Metadata) -> bool {
    metadata.file_attributes() & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM) != 0
}

fn drive_letter(path: &Path) -> io::Result<char> {
    if let Some(Component::Prefix(prefix)) = path.components().next()
        && let Prefix::Disk(letter) | Prefix::VerbatimDisk(letter) = prefix.kind()
    {
        return Ok(char::from(letter));
    }
    Err(denied())
}

pub(super) fn drive_name(path: &Path) -> io::Result<String> {
    Ok(format!("Drive {}", drive_letter(path)?))
}

pub(super) fn validate_source(path: &Path) -> io::Result<()> {
    // Avoid resolving UNC or device names, including named pipes, on behalf
    // of a caller. The selected object must have a drive-qualified path.
    drive_letter(path)?;
    if !path.is_absolute()
        || path.components().any(|part| match part {
            Component::Normal(name) => !name.to_str().is_some_and(valid_name),
            Component::ParentDir => true,
            _ => false,
        })
    {
        return Err(denied());
    }
    Ok(())
}

fn verify_final_path(file: &File, path: &Path) -> io::Result<()> {
    // Require the exact normalized spelling below our canonical root. Besides
    // redirects, this excludes short 8.3 aliases for otherwise hidden names.
    let expected = path.as_os_str().encode_wide();
    let mut actual = vec![0u16; expected.clone().count() + 1];
    // SAFETY: 'file' owns a live handle and 'actual' is writable for exactly
    // the advertised number of UTF-16 code units, including the terminator.
    let length = unsafe {
        GetFinalPathNameByHandleW(
            file.as_raw_handle(),
            actual.as_mut_ptr(),
            actual.len() as u32,
            FILE_NAME_NORMALIZED,
        )
    } as usize;
    if length == 0 {
        return Err(io::Error::last_os_error());
    }
    if length >= actual.len() || !expected.eq(actual[..length].iter().copied()) {
        return Err(denied());
    }
    Ok(())
}

pub(super) fn open_checked(path: &Path) -> io::Result<File> {
    // Attribute-only opens do not participate in Windows share checks.
    // Request read access and omit FILE_SHARE_DELETE to pin this component
    // against rename or deletion. Never follow a final junction.
    let file = File::options()
        .read(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS)
        .open(path)?;
    verify_final_path(&file, path)?;
    Ok(file)
}

pub(super) fn open_write_checked(path: &Path) -> io::Result<File> {
    // Open without truncating first so a symlink/reparse point or hidden file
    // is never modified before handle verification completes.
    let file = File::options()
        .read(true)
        .write(true)
        .create(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)?;
    verify_final_path(&file, path)?;
    let meta = file.metadata()?;
    if is_reparse_point(&meta) || hidden_or_system(&meta) || !meta.is_file() {
        return Err(denied());
    }
    file.set_len(0)?;
    Ok(file)
}

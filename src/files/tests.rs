use super::*;
use std::io::{Cursor, Read};
use tempfile::tempdir;
use zip::ZipArchive;

#[test]
fn a_single_file_never_grants_access_to_siblings() -> io::Result<()> {
    let dir = tempdir()?;
    let path = dir.path().join("private résumé.txt");
    fs::write(&path, "selected")?;
    fs::write(dir.path().join("other.txt"), "unselected")?;
    let scope = Scope::open(&path)?;
    assert_eq!(scope.name(), "private résumé.txt");
    assert_eq!(scope.path(), path);
    assert!(!scope.is_dir() && !scope.is_drive());
    assert_eq!(scope.entry("")?.size, 8);
    assert!(scope.entry("")?.modified.is_some());
    assert_eq!(io::read_to_string(scope.file("")?)?, "selected");
    assert!(scope.list("").is_err());
    assert!(scope.file("other.txt").is_err());
    assert!(scope.zip("", io::sink()).is_err());
    Ok(())
}

#[test]
fn decoded_paths_are_confined_even_when_a_name_is_known() -> io::Result<()> {
    let dir = tempdir()?;
    fs::create_dir_all(dir.path().join("shared/.private"))?;
    fs::write(dir.path().join("secret"), "secret")?;
    fs::write(dir.path().join("shared/.private/data"), "secret")?;
    fs::write(dir.path().join("shared/data"), "visible")?;
    let scope = Scope::open(&dir.path().join("shared"))?;
    assert_eq!(scope.list("")?.len(), 1);
    for path in [
        "..",
        "../secret",
        "/data",
        "./data",
        "data/",
        "data//data",
        "data.",
        r"..\secret",
        r"C:\",
        r"\\host\share",
        "data:stream",
        "data::$DATA",
        "NUL.txt",
        "COM1",
        "lpt².cfg",
        "PRN .txt",
        "data\0",
        ".private/data",
    ] {
        assert!(scope.entry(path).is_err(), "{path:?}");
        assert!(scope.file(path).is_err(), "{path:?}");
    }
    assert!(scope.file("").is_err());
    assert!(scope.list("data").is_err());
    assert!(!scope.entry("data")?.is_dir);
    Ok(())
}

#[test]
fn a_subfolder_zip_contains_only_visible_relative_names_and_data() -> io::Result<()> {
    let dir = tempdir()?;
    fs::create_dir_all(dir.path().join("album/empty"))?;
    fs::write(dir.path().join("album/ñ.mp3"), [1, 2, 3, 4])?;
    fs::write(dir.path().join("album/.secret"), "private")?;
    fs::write(dir.path().join("elsewhere"), "private")?;
    let scope = Scope::open(dir.path())?;
    let mut out = Vec::new();
    scope.zip("album", &mut out)?;
    let mut archive = ZipArchive::new(Cursor::new(out))?;
    assert_eq!(archive.len(), 3);
    assert!(archive.by_name("album/")?.is_dir());
    assert!(archive.by_name("album/empty/")?.is_dir());
    let mut bytes = Vec::new();
    archive.by_name("album/ñ.mp3")?.read_to_end(&mut bytes)?;
    assert_eq!(bytes, [1, 2, 3, 4]);
    Ok(())
}

#[cfg(any(unix, windows))]
#[test]
fn links_outside_the_root_are_never_listed_or_followed() -> io::Result<()> {
    let dir = tempdir()?;
    let shared = dir.path().join("shared");
    let outside = dir.path().join("outside");
    fs::create_dir(&shared)?;
    fs::create_dir(&outside)?;
    fs::write(outside.join("secret"), "private")?;
    let link = shared.join("shortcut");
    #[cfg(unix)]
    std::os::unix::fs::symlink(outside, &link)?;
    #[cfg(windows)]
    if let Err(error) = std::os::windows::fs::symlink_dir(outside, &link) {
        // Symlink creation requires developer mode or a user privilege.
        if error.raw_os_error() == Some(1314) {
            return Ok(());
        }
        return Err(error);
    }
    let scope = Scope::open(&shared)?;
    assert!(scope.list("")?.is_empty());
    assert!(scope.entry("shortcut").is_err());
    assert!(scope.file("shortcut/secret").is_err());
    assert!(Scope::open(&link).is_err());
    Ok(())
}

#[cfg(windows)]
#[test]
fn hidden_and_system_attributes_exclude_guessable_names() -> io::Result<()> {
    use std::os::windows::fs::OpenOptionsExt;
    use windows_sys::Win32::Storage::FileSystem::{FILE_ATTRIBUTE_HIDDEN, FILE_ATTRIBUTE_SYSTEM};
    let dir = tempdir()?;
    let scope = Scope::open(dir.path())?;
    for (name, flag) in [
        ("hidden", FILE_ATTRIBUTE_HIDDEN),
        ("system", FILE_ATTRIBUTE_SYSTEM),
    ] {
        File::options()
            .write(true)
            .create_new(true)
            .attributes(flag)
            .open(dir.path().join(name))?;
        assert!(scope.file(name).is_err());
    }
    assert!(scope.list("")?.is_empty());
    Ok(())
}

#[cfg(windows)]
#[test]
fn dos_aliases_cannot_bypass_hidden_parent_checks() -> io::Result<()> {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::Storage::FileSystem::GetShortPathNameW;

    let dir = tempdir()?;
    let private = dir.path().join(".private folder");
    fs::create_dir(&private)?;
    fs::write(private.join("secret"), "hidden")?;
    let name: Vec<_> = private.as_os_str().encode_wide().chain([0]).collect();
    let mut buffer = vec![0; 32768];
    // SAFETY: 'name' is NUL terminated and 'buffer' has the stated capacity.
    let len = unsafe { GetShortPathNameW(name.as_ptr(), buffer.as_mut_ptr(), buffer.len() as u32) }
        as usize;
    assert!(len > 0 && len < buffer.len());
    // Volumes without short names return the original long name.
    let short = String::from_utf16(&buffer[..len]).unwrap();
    let alias = short.rsplit('\\').next().unwrap();
    let scope = Scope::open(dir.path())?;
    assert!(scope.file(&format!("{alias}/secret")).is_err());
    assert!(scope.list(alias).is_err());
    Ok(())
}

#[cfg(windows)]
#[test]
fn drive_paths_are_distinguishable_from_other_directories() -> io::Result<()> {
    let dir = tempdir()?;
    let root = dir.path().ancestors().last().unwrap();
    let drive = Scope::open(root)?;
    assert!(drive.is_drive() && drive.is_dir());
    assert!(drive.name().starts_with("Drive "));
    Ok(())
}

#[cfg(windows)]
#[test]
fn switching_the_selection_cannot_silently_replace_a_shared_file() -> io::Result<()> {
    let dir = tempdir()?;
    let path = dir.path().join("selected");
    let backup = dir.path().join("backup");
    fs::write(&path, "shared")?;
    let scope = Scope::open(&path)?;
    assert!(fs::rename(&path, &backup).is_err());
    drop(scope);
    fs::rename(&path, &backup)
}

#[test]
fn archive_propagates_an_interrupted_output() -> io::Result<()> {
    struct Disconnected;
    impl io::Write for Disconnected {
        fn write(&mut self, _: &[u8]) -> io::Result<usize> {
            Err(io::ErrorKind::BrokenPipe.into())
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }

    let dir = tempdir()?;
    fs::write(dir.path().join("visible"), "example")?;
    let scope = Scope::open(dir.path())?;
    let err = scope.zip("", io::BufWriter::new(Disconnected)).unwrap_err();
    assert_eq!(err.kind(), io::ErrorKind::BrokenPipe);
    Ok(())
}

#[test]
fn confined_writes_enforce_scope_boundaries() -> io::Result<()> {
    use std::io::Write;
    let dir = tempdir()?;
    let shared = dir.path().join("shared");
    fs::create_dir(&shared)?;
    let scope = Scope::open(&shared)?;

    let (mut file, existed) = scope.write_file("hello.txt")?;
    assert!(!existed);
    file.write_all(b"first")?;
    drop(file);

    let (mut file, existed) = scope.write_file("hello.txt")?;
    assert!(existed);
    file.write_all(b"second")?;
    drop(file);
    assert_eq!(fs::read(shared.join("hello.txt"))?, b"second");

    let (name, mut unique) = scope.create_unique_file("", "hello.txt")?;
    assert_eq!(name, "hello (1).txt");
    unique.write_all(b"copy")?;
    drop(unique);

    scope.create_dir("sub")?;
    assert!(scope.create_dir("sub").is_err());
    assert!(!scope.rename("hello (1).txt", "sub/moved.txt", false)?);
    assert!(scope.rename("hello.txt", "sub/moved.txt", false).is_err());
    assert!(scope.rename("hello.txt", "sub/moved.txt", true)?);
    assert_eq!(fs::read(shared.join("sub/moved.txt"))?, b"second");

    assert!(!scope.copy_item("sub/moved.txt", "cloned.txt", false)?);
    assert_eq!(fs::read(shared.join("cloned.txt"))?, b"second");

    scope.remove("sub")?;
    assert!(!shared.join("sub").exists());

    for bad in ["", "..", "../escape.txt", ".secret", "CON.txt", "a:b"] {
        assert!(scope.write_file(bad).is_err(), "write_file({bad:?})");
        assert!(scope.create_dir(bad).is_err(), "create_dir({bad:?})");
        assert!(scope.remove(bad).is_err(), "remove({bad:?})");
    }

    let single = Scope::open(&shared.join("cloned.txt"))?;
    assert!(single.write_file("other.txt").is_err());
    assert!(single.remove("").is_err());
    Ok(())
}

#[test]
fn virtual_bundle_exposes_selected_items_and_zips_cleanly() -> io::Result<()> {
    let dir = tempdir()?;
    let a = dir.path().join("alpha.txt");
    let sub = dir.path().join("pics");
    fs::create_dir(&sub)?;
    let b = sub.join("alpha.txt");
    let secret = dir.path().join("unselected.txt");
    fs::write(&a, b"one")?;
    fs::write(&b, b"two")?;
    fs::write(&secret, b"nope")?;

    let bundle = Scope::open_many(&[a, b, sub])?;
    assert!(bundle.is_bundle() && bundle.is_dir() && !bundle.is_drive());
    assert_eq!(bundle.item_count(), 3);
    let entries = bundle.list("")?;
    assert_eq!(entries.len(), 3);
    assert_eq!(entries[0].name, "pics");
    assert_eq!(entries[1].name, "alpha (1).txt");
    assert_eq!(entries[2].name, "alpha.txt");
    assert_eq!(io::read_to_string(bundle.file("alpha.txt")?)?, "one");
    assert_eq!(io::read_to_string(bundle.file("alpha (1).txt")?)?, "two");
    assert_eq!(io::read_to_string(bundle.file("pics/alpha.txt")?)?, "two");
    assert!(bundle.file("unselected.txt").is_err());
    assert!(bundle.write_file("new.txt").is_err());

    let mut zipped = Vec::new();
    bundle.zip("", &mut zipped)?;
    let mut archive = ZipArchive::new(Cursor::new(zipped))?;
    let mut text = String::new();
    archive
        .by_name("3 items/alpha (1).txt")?
        .read_to_string(&mut text)?;
    assert_eq!(text, "two");
    Ok(())
}

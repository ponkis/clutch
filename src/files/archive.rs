use super::Scope;
use std::io::{self, Read, Seek, Write};
use zip::{CompressionMethod, ZipWriter, write::SimpleFileOptions};

// ZipWriter retains a central directory entry per member. Bound both the
// number of entries and the aggregate path length independently of file size.
const MAX_MEMBERS: usize = 100_000;
const MAX_NAME_BYTES: usize = 16 * 1024 * 1024;

struct Budget {
    members: usize,
    bytes: usize,
}

impl Scope {
    pub fn zip(&self, relative: &str, writer: impl Write) -> io::Result<()> {
        let root = self.entry(relative)?;
        if !root.is_dir {
            return Err(io::ErrorKind::NotADirectory.into());
        }
        let mut zip = ZipWriter::new_stream(writer);
        let mut budget = Budget {
            members: 1,
            bytes: root.name.len(),
        };
        self.append_folder(relative, &root.name, &mut zip, &mut budget)?;
        zip.finish()?.flush()
    }

    fn append_folder(
        &self,
        relative: &str,
        folder: &str,
        zip: &mut ZipWriter<impl Write + Seek>,
        budget: &mut Budget,
    ) -> io::Result<()> {
        let options = SimpleFileOptions::default().compression_method(CompressionMethod::Stored);
        zip.add_directory(folder, options)?;
        let children = self.list(relative)?;
        budget.members += children.len();
        for child in &children {
            budget.bytes += folder.len() + 1 + child.name.len();
        }
        if budget.members > MAX_MEMBERS || budget.bytes > MAX_NAME_BYTES {
            return Err(io::Error::other("Choose a smaller folder to download"));
        }
        for child in children {
            let path = if relative.is_empty() {
                child.name.clone()
            } else {
                format!("{relative}/{}", child.name)
            };
            let member = format!("{folder}/{}", child.name);
            if child.is_dir {
                self.append_folder(&path, &member, zip, budget)?;
            } else {
                let file = self.file(&path)?;
                let size = file.metadata()?.len();
                zip.start_file(member, options.large_file(size >= u32::MAX as u64))?;
                if io::copy(&mut file.take(size), zip)? != size {
                    return Err(io::ErrorKind::UnexpectedEof.into());
                }
            }
        }
        Ok(())
    }
}

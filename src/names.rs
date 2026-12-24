//! Dictionary-based random device names ending with "Clutch" and custom device name normalization.

pub const MAX_DEVICE_NAME_CHARS: usize = 64;

const ADJECTIVES: &[&str] = &[
    "Amber", "Arctic", "Autumn", "Azure", "Bold", "Breezy", "Bright", "Brisk", "Calm", "Cedar",
    "Clear", "Clever", "Cobalt", "Cool", "Copper", "Coral", "Cosmic", "Crimson", "Crisp", "Daring",
    "Eager", "Emerald", "Fair", "Fast", "Friendly", "Gentle", "Gilded", "Golden", "Grand", "Happy",
    "Indigo", "Ivory", "Jade", "Jolly", "Kind", "Lively", "Lucky", "Lunar", "Mellow", "Mighty",
    "Misty", "Nimble", "Noble", "Nordic", "Ocean", "Olive", "Opal", "Pacific", "Peaceful", "Polar",
    "Proud", "Quick", "Quiet", "Radiant", "Rapid", "Royal", "Ruby", "Rustic", "Saffron", "Scarlet",
    "Serene", "Silver", "Solar", "Steady", "Sunny", "Swift", "Teal", "Velvet", "Vibrant", "Vivid",
    "Warm", "Wild",
];

const NOUNS: &[&str] = &[
    "Acorn",
    "Albatross",
    "Anchor",
    "Aurora",
    "Badger",
    "Beacon",
    "Birch",
    "Bison",
    "Breeze",
    "Canyon",
    "Cheetah",
    "Cloud",
    "Comet",
    "Compass",
    "Condor",
    "Crane",
    "Creek",
    "Cypress",
    "Dolphin",
    "Eagle",
    "Ember",
    "Falcon",
    "Fern",
    "Finch",
    "Fjord",
    "Fox",
    "Glacier",
    "Harbor",
    "Hawk",
    "Heron",
    "Horizon",
    "Island",
    "Jaguar",
    "Kestrel",
    "Lagoon",
    "Lantern",
    "Lark",
    "Lotus",
    "Lynx",
    "Mango",
    "Maple",
    "Meadow",
    "Meteor",
    "Nebula",
    "Oak",
    "Orchid",
    "Osprey",
    "Otter",
    "Owl",
    "Panda",
    "Peak",
    "Pebble",
    "Pelican",
    "Penguin",
    "Phoenix",
    "Pine",
    "Prism",
    "Puffin",
    "Quasar",
    "Raven",
    "Reef",
    "River",
    "Robin",
    "Sequoia",
    "Sparrow",
    "Spruce",
    "Starling",
    "Summit",
    "Tiger",
    "Timber",
    "Toucan",
    "Tundra",
    "Valley",
    "Voyager",
    "Walrus",
    "Willow",
    "Wolf",
    "Wren",
];

fn random_index(len: usize) -> Option<usize> {
    let len_u32 = u32::try_from(len).ok()?;
    if len_u32 == 0 {
        return None;
    }
    let limit = u32::MAX - (u32::MAX % len_u32);
    loop {
        let mut buf = [0u8; 4];
        getrandom::fill(&mut buf).ok()?;
        let val = u32::from_le_bytes(buf);
        if val < limit {
            return Some((val % len_u32) as usize);
        }
    }
}

/// Generates a friendly random device name in the form `<Adjective> <Noun> Clutch`.
pub fn generate_device_name() -> String {
    let adj = random_index(ADJECTIVES.len())
        .map(|i| ADJECTIVES[i])
        .unwrap_or("Swift");
    let noun = random_index(NOUNS.len())
        .map(|i| NOUNS[i])
        .unwrap_or("Falcon");
    format!("{adj} {noun} Clutch")
}

/// Generates a random device name that differs from `current` (case-insensitive).
pub fn generate_different_device_name(current: &str) -> String {
    for _ in 0..16 {
        let candidate = generate_device_name();
        if !candidate.eq_ignore_ascii_case(current.trim()) {
            return candidate;
        }
    }
    generate_device_name()
}

/// Validates and normalizes a user-supplied device name for LocalSend announcements.
pub fn normalize_device_name(raw: &str) -> Result<String, &'static str> {
    let mut cleaned = String::with_capacity(raw.len());
    for ch in raw.chars() {
        if matches!(ch, '\r' | '\n' | '\t') {
            cleaned.push(' ');
        } else if !ch.is_control() {
            cleaned.push(ch);
        }
    }
    let trimmed = cleaned.trim();
    if trimmed.is_empty() {
        return Err("Device name cannot be empty.");
    }
    if trimmed.chars().count() > MAX_DEVICE_NAME_CHARS {
        return Err("Device name must be 64 characters or fewer.");
    }
    Ok(trimmed.to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashSet;

    #[test]
    fn generated_names_use_dictionary_and_end_with_clutch() {
        let mut seen = HashSet::new();
        for _ in 0..40 {
            let name = generate_device_name();
            let parts: Vec<&str> = name.split(' ').collect();
            assert_eq!(parts.len(), 3, "unexpected name format: {name}");
            assert!(ADJECTIVES.contains(&parts[0]), "unknown adjective: {name}");
            assert!(NOUNS.contains(&parts[1]), "unknown noun: {name}");
            assert_eq!(parts[2], "Clutch");
            seen.insert(name);
        }
        assert!(seen.len() > 10, "expected variety in generated names");
    }

    #[test]
    fn generate_different_avoids_current_name() {
        let current = generate_device_name();
        for _ in 0..20 {
            let next = generate_different_device_name(&current);
            assert!(!next.eq_ignore_ascii_case(&current));
        }
    }

    #[test]
    fn normalize_device_name_trims_sanitizes_and_validates() {
        assert_eq!(
            normalize_device_name("  Alex's Desktop  ").unwrap(),
            "Alex's Desktop"
        );
        assert_eq!(
            normalize_device_name("Studio\tPC\r\n\x00").unwrap(),
            "Studio PC"
        );
        assert!(normalize_device_name("   \t\r\n  ").is_err());
        assert!(normalize_device_name("\x00\x07").is_err());
        let exact = "a".repeat(MAX_DEVICE_NAME_CHARS);
        assert_eq!(normalize_device_name(&exact).unwrap(), exact);
        let too_long = "a".repeat(MAX_DEVICE_NAME_CHARS + 1);
        assert!(normalize_device_name(&too_long).is_err());
    }
}

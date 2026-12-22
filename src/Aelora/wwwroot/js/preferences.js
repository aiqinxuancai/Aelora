export function readPreference(key, legacyKey) {
  let legacy;
  try {
    const value = localStorage.getItem(key);
    if (value !== null) return value;
    legacy = localStorage.getItem(legacyKey);
  } catch {
    return null;
  }
  if (legacy !== null) {
    try {
      localStorage.setItem(key, legacy);
    } catch {}
  }
  return legacy;
}

export function writePreference(key, value) {
  try {
    localStorage.setItem(key, value);
  } catch {}
}
